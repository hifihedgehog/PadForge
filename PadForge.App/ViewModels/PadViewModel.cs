using System;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PadForge.Common.Input;
using PadForge.Engine;
using PadForge.Engine.Data;
using PadForge.Resources.Strings;
using PadForge.Services;

namespace PadForge.ViewModels
{
    /// <summary>Localized display + canonical-value pair for combo-box
    /// option lists where the stored value must stay locale-stable
    /// (e.g. gyro space "Local"/"Player"/"World", output curve names,
    /// units selector). Display is a lazy lookup against
    /// <c>Strings.Instance</c> so the visible text follows the current
    /// UI culture without rebuilding the list.</summary>
    public sealed class GyroLabeledOption : System.ComponentModel.INotifyPropertyChanged
    {
        private readonly Func<string> _displayLookup;
        public GyroLabeledOption(Func<string> displayLookup, string value)
        {
            _displayLookup = displayLookup;
            Value = value;
            // A box shows an entry's text as it read it once. The entry
            // says when the language changed, so the box reads it again and
            // the list never has to be replaced under a selection. Held
            // weakly by Strings, so no unsubscribe is owed.
            Strings.CultureChanged += OnCultureChanged;
        }

        public event System.ComponentModel.PropertyChangedEventHandler PropertyChanged;

        private void OnCultureChanged()
            => PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(Display)));

        public string Display => _displayLookup?.Invoke() ?? Value;
        public string Value { get; }
        public override string ToString() => Display;
        // Equal by Value: a box finds its pick in a list made again (for a new language, or on a read)
        // by Equals, and an item equal only to itself made the box write null and drop the pick.
        public override bool Equals(object obj) => obj is GyroLabeledOption o && string.Equals(o.Value, Value, System.StringComparison.Ordinal);
        public override int GetHashCode() => Value?.GetHashCode(System.StringComparison.Ordinal) ?? 0;
    }

    /// <summary>
    /// ViewModel for a single virtual controller slot (one of 16 pads).
    /// Features:
    ///   #1 — Multi-device selection: SelectedMappedDevice picks which device to configure
    ///   #2 — Expanded deadzones: per-axis X/Y, trigger deadzones, anti-deadzone, linear
    ///   #4 — Macro foundation: trigger combos → action sequences
    /// </summary>
    public partial class PadViewModel : ViewModelBase, Common.IRecordedInputs
    {
        /// <summary>Set by any PropertyChanged on this VM; cleared by
        /// InputService after SyncViewModelToPadSettings pushes the VM
        /// into the selected device's PadSetting. Idle pads (no engine
        /// feed changes, no user edits) raise nothing because every VM
        /// write is SetProperty equality-guarded, so the 30 Hz sync's
        /// ~80 string formats per pad skip entirely. Starts true so the
        /// first tick always syncs. UI-thread only.</summary>
        internal bool SettingsSyncDirty = true;

        /// <summary>Set by InputService around its 30 Hz telemetry-mirror
        /// block (live sticks/gyro/meters): those writes are display state,
        /// not settings, and without this every frame of controller motion
        /// re-armed the full ~80-format settings serialization. UI-thread
        /// only, always cleared in a finally.</summary>
        internal bool SuppressSettingsDirty;

        public PadViewModel(int padIndex)
        {
            PadIndex = padIndex;
            _slotNumber = padIndex + 1;
            PropertyChanged += (_, __) => { if (!SuppressSettingsDirty) SettingsSyncDirty = true; };
            Title = string.Format(Strings.Instance.Main_VirtualController_Format, padIndex + 1);
            SlotLabel = string.Format(Strings.Instance.Main_VirtualController_Format, padIndex + 1);
            _extendedConfig.PropertyChanged += OnExtendedConfigPropertyChanged;
            // AvailableProfiles is a computed property that reads from
            // HMaestroProfileCatalog. When the catalog reloads (e.g. after
            // a user import), raise PropertyChanged so the dropdown's
            // ItemsSource binding picks up the new entries.
            HMaestroProfileCatalog.CatalogReloaded += OnCatalogReloaded;
            // #390 macro cells: a macro rename retags this slot's menu
            // cells. Static hook, filtered by PadIndex inside. Both hooks
            // hold this VM weakly, so no unsubscribe leg exists: the app's
            // sixteen live as long as the main view model holds them, and a
            // VM nothing holds is collected and stops being rebuilt.
            MacroItem.Renamed += OnMacroRenamed;
            // The pipeline chips cache which rows own them. Hooked before
            // the first RebuildMappings so the first rows flag them too.
            Mappings.CollectionChanged += OnMappingsChangedForPipelineChips;
            // The list's columns follow the rows and the devices.
            InitList();
            // The Sound Macros fold reads the macros and their steps, and an
            // Open Menu step reads this slot's menus.
            Macros.CollectionChanged += OnMacrosChanged;
            // Bass Shakers rows (#236): the four fixed voice items exist
            // for the slot's lifetime. Built before RebuildMappings because
            // its ReloadRumbleAudio leg re-seeds them from the slot set.
            for (int i = 0; i < RumbleAudioConfig.SourceOrder.Length; i++)
                RumbleAudioVoices.Add(new RumbleAudioVoiceItem(this, i));
            RebuildMappings();
            RebuildStickConfigs();
            RebuildTriggerConfigs();
            // Seed the layer tab strip with just Base so the binding has
            // a non-null collection from construction time. InputService
            // calls RebuildLayerTabs with the slot's actual activators
            // during ApplyProfile and after any add / edit / delete.
            RebuildLayerTabs(null);
            // The Engage card's Gyro On Buttons list. It was built only when
            // the activation's text or the shown layer changed, so a
            // controller with no entry yet had nothing to tick once a mode
            // asked for buttons.
            ShowGyroActivationLayer();
        }

        private void OnCatalogReloaded(object sender, EventArgs e)
        {
            OnPropertyChanged(nameof(AvailableProfiles));
            OnPropertyChanged(nameof(PresetChoices));
        }

        protected override void OnCultureChanged()
        {
            // The layer picker's synthetic "Any layer" label is snapshotted
            // into its entry at build time (audit 2026-07-25, C2), so a
            // language switch left the previous wording standing until some
            // unrelated layer edit rebuilt the tabs. Dirty suppression
            // (round four, R24): the rebuild raises properties this VM's
            // dirty hook listens to, and a language switch is a read-only
            // action that must not schedule a settings write for 16 slots.
            // (Round six, R7: the round-five X13 MacroItem suppress flag
            // that used to wrap this call guarded a macro-side re-notify
            // the in-place reconcile made unnecessary; both are gone.)
            var slotSetsForCulture = PadForge.Common.Input.SettingsManager.SlotMappingSets;
            bool prevSuppress = SuppressSettingsDirty;
            SuppressSettingsDirty = true;
            try
            {
                RebuildLayerTabs(slotSetsForCulture != null && PadIndex >= 0 && PadIndex < slotSetsForCulture.Length
                    ? slotSetsForCulture[PadIndex]?.ShiftActivators
                    : null);

            Title = string.Format(Strings.Instance.Main_VirtualController_Format, PadIndex + 1);
            SlotLabel = string.Format(Strings.Instance.Main_VirtualController_Format, PadIndex + 1);

            // Rebuild mappings so target labels (Back, Start, etc.) and source display
            // text are re-evaluated in the new language.
            RebuildMappings();
            RebuildStickConfigs();
            RebuildTriggerConfigs();

            // Map All button text + tooltip are computed-on-demand off
            // Strings.Instance.*. Without an explicit notification the
            // bindings keep the old language's value until the next
            // IsMapAllActive flip.
            OnPropertyChanged(nameof(MapAllButtonText));
            // The first section's name and the picture's hint are read off
            // Strings.Instance the same way (#574).
            OnPropertyChanged(nameof(FirstSectionName));
            OnPropertyChanged(nameof(PictureHintText));
            OnPropertyChanged(nameof(MapAllButtonTooltip));
            // The Engage card's Gyro On pickers and button names are read
            // off Strings.Instance as they are built. Showing the layer
            // raises both lists and then the picks.
            ShowGyroActivationLayer();
            // The line under the picture and the folded SOCD line's value
            // are worded from the string table the same way (#574).
            OnPropertyChanged(nameof(PictureLineText));
            OnPropertyChanged(nameof(SocdSummary));
            _kbmConfig?.RaiseLocalizedChanged();
            OnPropertyChanged(nameof(OutputTypeDisplayName));
            OnPropertyChanged(nameof(PresetChoices));
            OnPropertyChanged(nameof(PresetDisplayName));
            // Words read from the string table that nothing else raises:
            // the roster's spoken battery and the Bass Shakers tones. An
            // option of the motion lists raises its own text, so a box of
            // one needs no raise. The Grip fold's summary is made from its
            // list, and reads it again when the list's name is raised.
            foreach (var dev in MappedDevices) dev.RaiseWords();
            foreach (var voice in RumbleAudioVoices) voice.RaiseWords();
            OnPropertyChanged(nameof(MotionGripOptions));
            RaiseMagCalibration();
            RaiseCenteringWords();

            // Pipeline chip summaries carry localized preset names, so
            // the memo and the cached config both re-localize.
            _matchPresetCache.Clear();
            _pipelineChipsConfigDirty = true;
            }
            finally
            {
                // The suppression covers the WHOLE culture refresh, not just
                // RebuildLayerTabs. Title / SlotLabel are SetProperty-backed
                // and RebuildMappings raises plenty more, all of which
                // reached this VM's dirty hook and scheduled a settings write
                // for 16 slots on every language switch, exactly what the
                // comment above says must not happen (round 34).
                SuppressSettingsDirty = prevSuppress;
            }
        }

        /// <summary>Zero-based pad slot index (0–15).</summary>
        public int PadIndex { get; }

        // Shift activator UI lands in the Phase 6 commit chain (v1+).
        // ShiftActivators authored in PadPage.Mappings drive
        // MappingSet.ShiftActivators; the engine's
        // InputManager.Step3.MappingSetEval.ResolveActiveLayerMask reads
        // that list and resolves the active layer mask via last-engaged-
        // wins. Empty ShiftActivators list = no shift layers; the engine
        // returns "Base" and the pipeline behaves as single-layer.

        /// <summary>
        /// Callback invoked when a config item property changes that needs to be persisted.
        /// Wired by MainWindow to call SettingsService.MarkDirty().
        /// </summary>
        public Action ConfigItemDirtyCallback { get; set; }

        /// <summary>Wired by MainWindow to re-stamp the engine's per-slot MappingSets
        /// immediately on a steering-mode change (including Reset all -> Direct), so the
        /// stick stops/starts steering at once instead of after the 2s autosave.</summary>
        public Action SteeringModeChangedCallback { get; set; }

        /// <summary>Wired by MainWindow to write the edits of the pages to the
        /// stored rows and settings now, for a change that reads them. The next
        /// tick writes them otherwise, up to a quarter of a second
        /// later.</summary>
        public Action CommitEditsCallback { get; set; }

        private int _slotNumber;
        /// <summary>One-based sequential number among active slots, for display.</summary>
        public int SlotNumber
        {
            get => _slotNumber;
            set => SetProperty(ref _slotNumber, value);
        }

        private string _slotLabel;
        /// <summary>Display label (e.g., "Virtual Controller 1").</summary>
        public string SlotLabel
        {
            get => _slotLabel;
            set => SetProperty(ref _slotLabel, value);
        }

        // ═══════════════════════════════════════════════
        //  Output type (Xbox / PlayStation)
        // ═══════════════════════════════════════════════

        private VirtualControllerType _outputType;

        /// <summary>Virtual controller output type for this slot.</summary>
        public VirtualControllerType OutputType
        {
            get => _outputType;
            set
            {
                bool stickYWentDown = SettingsService.StickYGoesDown(_outputType);
                if (SetProperty(ref _outputType, value))
                {
                    // The new category's default owns the slot's wire from
                    // here, stamped before the default assignment below runs
                    // the ProfileId setter. On the slot the Pad page is bound
                    // to, the Preset picker's binding runs it first, with
                    // null, as the new list takes its pick away, and the
                    // setter moves nothing for a null. A type
                    // change never carries mapping data onto a new wire: a
                    // user's change re-authors the slot for the new type
                    // first (ReAutoMapSlot), and load, profile apply and slot
                    // compaction install the incoming sets and stamp their
                    // own profile right after. Left on the outgoing profile's
                    // stamp, the default assignment read as a live re-target
                    // and translated, filled and merged the incoming sets
                    // from the outgoing wire: a profile switch or a slot
                    // compaction that turned an Xbox slot into a Nintendo one
                    // pruned the Switch 2 Pro rows and stripped every source
                    // of a device not yet assigned.
                    string defaultProfileId = PadForge.Common.Input.InputManager.GetDefaultProfileId(value);
                    SettingsManager.StampNintendoWire(PadIndex, defaultProfileId);

                    // Raise AvailableProfiles FIRST so the dropdown's
                    // ItemsSource refreshes to the new category's profile
                    // list BEFORE the ProfileId assignment below triggers
                    // the SelectedValue binding. With the old order (ProfileId
                    // first), SelectedValue resolved against the stale
                    // previous-category ItemsSource, failed to match, and
                    // left the dropdown visually blank even though the
                    // backend was running with the correct default profile.
                    OnPropertyChanged(nameof(AvailableProfiles));
                    OnPropertyChanged(nameof(PresetChoices));
                    OnPropertyChanged(nameof(HasHMaestroProfileBar));
                    OnPropertyChanged(nameof(OutputTypeDisplayName));
                    // The header's type chip draws the type (#574).
                    OnPropertyChanged(nameof(TypeGeometry));
                    OnPropertyChanged(nameof(TypeGlyph));
                    // Bass Shakers group (#236): slot-type gate follows the
                    // output type, never a physical-device capability.
                    OnPropertyChanged(nameof(RumbleAudioTabVisible));
                    OnPropertyChanged(nameof(OutputTabVisible));
                    OnPropertyChanged(nameof(ShowOutputGroup));
                    OnPropertyChanged(nameof(ShowMidiCard));
                    OnPropertyChanged(nameof(ShowExtendedCard));
                    // The header says SteamVR's state on a VR slot (#574).
                    OnPropertyChanged(nameof(ShowSteamVrState));
                    // The foot of the picture's card is a Keyboard + Mouse
                    // slot's (#574).
                    OnPropertyChanged(nameof(ShowKbmFoot));
                    OnPropertyChanged(nameof(ShowPickedValue));
                    OnPropertyChanged(nameof(ShowRowValue));
                    OnPropertyChanged(nameof(ShowVrFoot));
                    OnPropertyChanged(nameof(FirstSectionName));
                    OnPropertyChanged(nameof(PictureHintText));
                    OnPropertyChanged(nameof(PictureIsCardFoot));
                    // The table scope only exists on a Keyboard + Mouse slot.
                    // Its box disappears with the slot type, so leaving the
                    // value set would strand a filter nothing can clear.
                    OnPropertyChanged(nameof(KbmSocdCardVisible));
                    OnPropertyChanged(nameof(KbmSocdEditorVisible));
                    OnPropertyChanged(nameof(KbmSurfaceScopeVisible));
                    _mappingSurfaceScope = "All";
                    OnPropertyChanged(nameof(MappingSurfaceScope));
                    if (!OutputTabVisible && SelectedConfigTab == OutputTabIndex)
                        SelectedConfigTab = 0;

                    // Category change invalidates the previous HIDMaestro
                    // profile slug. Assign the new category's default so the
                    // dropdown lands on a valid selection immediately. The
                    // engine-side fallback still catches null, but the UI
                    // binds to ProfileId directly.
                    ProfileId = defaultProfileId;
                    // Raised here as well as in the ProfileId setter: a move
                    // between two types with no HIDMaestro profile (Keyboard +
                    // Mouse to MIDI) leaves the id null, and the name changes.
                    OnPropertyChanged(nameof(PresetDisplayName));
                    ResetDeadZoneSettings();
                    RebuildMappings();
                    RebuildStickConfigs();
                    RebuildTriggerConfigs();
                    SyncMacroButtonStyle();
                    // An axis trigger's direction counts from the controller's
                    // own Y. It is turned with it, so the same push of the
                    // stick still fires the macro. A profile and the settings
                    // file bring the macros of the new type along.
                    if (!InputService.MacrosComeAnew && SettingsService.StickYGoesDown(value) != stickYWentDown)
                        foreach (var macro in Macros)
                            macro.TurnStickYDirections();
                    // Preview handover: the raw bridge's change-detect
                    // shadow must not survive a type switch, or a
                    // re-switch to Nintendo whose first raw frames equal
                    // the stale shadow leaves the previous era's preview
                    // (a lit button, an off-center stick) frozen until an
                    // input changes. Clearing the flag forces the next
                    // raw push to rewrite the full preview surface.
                    _hasLastRawSnapshot = false;
                }
            }
        }

        private string _profileId;
        /// <summary>
        /// HIDMaestro profile slug for this slot (e.g. "xbox-360-wired",
        /// "dualsense", "logitech-g920"). Null/empty falls back to the
        /// active category's default profile in CreateVirtualController.
        /// </summary>
        public string ProfileId
        {
            get => _profileId;
            set
            {
                if (SetProperty(ref _profileId, value))
                {
                    // Raw targets are WIRE-RELATIVE, and the lettered
                    // families share almost no indices: the two Switch
                    // families, and the three Valve ones. Move the existing
                    // bindings by role before anything rebuilds against the
                    // new wire, or every one of them keeps its index and
                    // silently changes meaning. The translation keys on
                    // SettingsManager's wire stamp, NOT on this setter's
                    // previous value: restore/apply/import paths stamp the
                    // incoming wire first and this call no-ops for them, so
                    // only a live user change translates.
                    //
                    // Read the stamp BEFORE translating, which overwrites it.
                    string fromWire = SettingsManager.GetWireStamp(PadIndex);
                    // A null names no wire, so it moves nothing. The Preset
                    // picker writes one whenever a list change takes its
                    // pick away, and a type change raises the new type's
                    // list before it assigns the new default. Read as a
                    // move, that null pruned an incoming Nintendo set past
                    // the original Pro Controller's fourteen buttons, and on
                    // a Nintendo or Extended slot it merged the sets before
                    // the profile had assigned their devices, which stripped
                    // those devices' sources.
                    bool liveRetarget = !string.IsNullOrEmpty(fromWire)
                        && !string.IsNullOrEmpty(value)
                        && !string.Equals(fromWire, value, System.StringComparison.OrdinalIgnoreCase);
                    // The stored rows move and fill below, and the page then
                    // shows them again. An edit of the last tick is in them
                    // first, or it would be lost.
                    if (liveRetarget) CommitEditsCallback?.Invoke();
                    // An unknown stamp adopts this profile and moves nothing,
                    // the contract SettingsManager documents for it. Without
                    // the adopt a null stamp stayed null, and every later
                    // change on the slot read as a restore.
                    if (string.IsNullOrEmpty(fromWire))
                        SettingsManager.StampNintendoWire(PadIndex, value);

                    // Extended carries the three VALVE wires, which need the
                    // same move Nintendo has always had and never got: a
                    // slot switched from the Steam Deck to the 2015 Steam
                    // Controller kept Steam on RawBtn10, which is the left
                    // grip over there, and kept a left pad click on RawBtn16,
                    // which is off the end of that 14-button wire.
                    //
                    // Both sides must be LETTERED. NintendoPreviewMap falls
                    // back to the Switch Pro table for an unlettered id, so
                    // translating a numbered Extended profile would map its
                    // rows onto a wire that has nothing to do with them.
                    bool bothLettered = Models2D.NintendoPreviewMap.IsLettered(value)
                        && Models2D.NintendoPreviewMap.IsLettered(fromWire);
                    // What the user cleared is read while the rows are still
                    // the outgoing preset's, for the rows made below and for
                    // the presets after this one.
                    var cleared = liveRetarget && _outputType is VirtualControllerType.Extended or VirtualControllerType.Nintendo
                        ? DeviceService.RowsTheUserCleared(PadIndex, _outputType, fromWire, _extendedConfig, value) : null;
                    if (liveRetarget
                        && (_outputType == VirtualControllerType.Nintendo || bothLettered))
                        SettingsManager.TranslateNintendoRawMappings(PadIndex, value);
                    else if (liveRetarget)
                        SettingsManager.StampNintendoWire(PadIndex, value);

                    // For Extended slots, the profile defines the VC's layout.
                    // Sync ExtendedConfig's stick/trigger/POV/button counts from
                    // the newly-selected profile's HID descriptor metadata,
                    // then rebuild the mapping grid + stick/trigger configs
                    // so the UI reflects the profile's actual axes/buttons.
                    // Xbox / PlayStation slots have fixed layouts that don't
                    // vary per profile, so no rebuild is needed there.
                    // Nintendo rides the same profile-driven resync (its
                    // bucket has no synthetic Custom entry, so the
                    // Customize force below can never fire for it).
                    if (_outputType is VirtualControllerType.Extended
                        or VirtualControllerType.Nintendo)
                    {
                        // Then AUTOMAP what the new profile added. The
                        // translation above moves what was already bound;
                        // it cannot fill a target the outgoing wire never
                        // had, and those are exactly the rows that came up
                        // empty when switching to a Valve profile. What the
                        // user bound stays, and so does a row the user
                        // cleared, on the outgoing wire too. It runs only on a
                        // live re-target, so a restore fills nothing.
                        //
                        // Merge into the slot's MappingSet before the
                        // rebuild below, the same order the type-change path
                        // uses: the grid rebuilds from the set, and the save
                        // pipeline regenerates settings from the grid, so a
                        // rebuild over a pre-merge set persists a skeleton
                        // over the truth.
                        if (liveRetarget)
                        {
                            // Nothing moved above unless both presets have
                            // named rows. A numbered preset's rows follow how
                            // many sticks and triggers it has, so a device
                            // whose rows are still the automap's is mapped
                            // again. The config is the outgoing preset's until
                            // the sync below.
                            ExtendedSlotConfig layout = null;
                            if (_outputType == VirtualControllerType.Extended)
                            {
                                layout = new ExtendedSlotConfig();
                                SeedExtendedConfigFromProfile(layout);
                                if (!bothLettered)
                                    DeviceService.MapUntouchedDevicesAgain(PadIndex, fromWire, _extendedConfig, value, layout, cleared);
                            }
                            DeviceService.FillEmptyAutoMappingsForSlot(PadIndex, _outputType, value, cleared, layout);
                            SettingsService.RefreshMappingSetsFromLegacy();
                        }

                        // The raw preview's change-detect shadow is keyed on
                        // the raw arrays alone, and every byte in them is read
                        // through THIS profile's wire table. Identical frames
                        // across a same-type profile switch therefore skipped
                        // the push and left the preview drawing the outgoing
                        // profile's roles. The type change already drops the
                        // shadow for the same reason.
                        _hasLastRawSnapshot = false;
                        SyncExtendedConfigFromProfile();
                        // Force Customize on whenever the user picks the
                        // synthetic "Custom" entry — it's only useful as a
                        // customization target, so making the user toggle
                        // Customize separately would be UX friction. Other
                        // profiles keep Customize in its current state.
                        if (string.Equals(value, HMaestroProfileCatalog.CustomProfileId, System.StringComparison.Ordinal))
                            _extendedConfig.Customize = true;
                        RebuildMappings();
                        RebuildStickConfigs();
                        RebuildTriggerConfigs();
                        // Macro / menu button lettering follows the profile
                        // on Extended slots (#215, Switch Pro letters).
                        SyncMacroButtonStyle();
                        // Bass Shakers gate (#236): an uncustomized slot
                        // follows the newly-picked profile's descriptor.
                        RefreshRumbleAudioTabGate();
                    }
                    else if (_outputType is VirtualControllerType.Xbox
                             or VirtualControllerType.PlayStation)
                    {
                        // Profile-gated rows exist inside both fixed
                        // layouts now: Xbox Series adds Share, the
                        // DualSense family adds Mic Mute, and the Edge
                        // adds its paddle / Fn pairs. A profile change
                        // within the category must rebuild the list or
                        // the previous profile's rows go stale (the
                        // dualsense-default slot would keep a Mic Mute
                        // row after switching to a DualShock 4).
                        //
                        // A live change fills, from the slot's pads, what the
                        // new preset's default maps and the outgoing one's
                        // does not: a DualShock 3 preset's pressure rows
                        // (discussion #476), and the touchpad,
                        // Mic Mute and Edge rows a DualShock 3 preset withheld
                        // at assign. Merged into the set before the rebuild
                        // for the reason the Extended branch gives. A restore
                        // stamps first, so it fills nothing.
                        if (liveRetarget && _outputType == VirtualControllerType.PlayStation
                            && DeviceService.FillEmptyPresetMappingsForSlot(PadIndex, fromWire, value))
                            SettingsService.RefreshMappingSetsFromLegacy();
                        RebuildMappings();
                        // The DualShock 3 presets letter the macro and menu
                        // buttons Select and Start, the other PlayStation
                        // presets Share and Options.
                        SyncMacroButtonStyle();
                    }
                    OnPropertyChanged(nameof(PresetDisplayName));
                    // After the counts, so that a box that goes off with the
                    // focus in it writes back what the preset gave it.
                    OnPropertyChanged(nameof(CanChangeReport));
                    ConfigItemDirtyCallback?.Invoke();
                }
            }
        }

        /// <summary>Whether the counts, the force feedback switch and a 1:1
        /// clone of the Extended card can change the report the controller
        /// sends. Not on a preset whose report PadForge lays out itself
        /// (<see cref="HMaestroProfileCatalog.HasOwnPacker"/>): the card shows
        /// them off there.</summary>
        public bool CanChangeReport => !HMaestroProfileCatalog.HasOwnPacker(_profileId);

        /// <summary>
        /// Populates ExtendedConfig's layout counts from the active HIDMaestro
        /// profile so the dynamic Extended mapping grid auto-sizes to match
        /// the profile's actual HID descriptor. Counts come from
        /// HMProfile's v1.3.9 simple view (its sticks and triggers through
        /// HMaestroProfileCatalog.RowsOf), which derives from the profile's
        /// Layout block when authored, falling back to the descriptor-shape
        /// classifier otherwise. POVs come from HasHat, and buttons from
        /// ButtonCount.
        ///
        /// <para>The earlier <c>AxisCount / 2</c> formula assumed every
        /// profile fit the canonical "two sticks then trailing triggers"
        /// gamepad convention. That breaks on wheels (Logitech G25 reports
        /// 4 axes that are actually 1 stick + 3 triggers, not 2 + 0),
        /// flight sticks (1 stick + throttle, not 0.5 stick + ...), and
        /// every other non-gamepad shape. v1.3.9's sticks and triggers
        /// account for the descriptor's role tags (HMSimpleStick is paired
        /// X+Y, HMSimpleTrigger is single-axis) so the row count finally
        /// matches the physical device.</para>
        ///
        /// <para>Sets Preset to Custom so downstream isExtended checks route
        /// through the dynamic mapping path rather than the fixed Xbox layout.</para>
        /// </summary>
        /// <remarks>THE one place a profile's HID descriptor turns into the
        /// slot's layout counts. It is not a display helper: the counts it
        /// writes are what Step 5 builds the virtual controller from, and it
        /// carries the Nintendo lettered-count and Valve wire-table
        /// corrections that a raw AxisCount reading gets wrong. Internal so
        /// the Extended card's Reset uses it instead of keeping a third,
        /// cruder copy of the same derivation (#395).</remarks>
        internal void SyncExtendedConfigFromProfile()
            => SeedExtendedConfigFromProfile(_extendedConfig);

        internal void SeedExtendedConfigFromProfile(ExtendedSlotConfig target)
            => SeedExtendedConfigFromProfile(target, AvailableProfiles?.FirstOrDefault(p =>
                string.Equals(p.Id, _profileId, System.StringComparison.OrdinalIgnoreCase)));

        /// <summary>The same for a preset the slot does not have yet, as when
        /// its type is about to change. Null leaves the target as it is.</summary>
        internal static void SeedExtendedConfigFromProfile(ExtendedSlotConfig target, HIDMaestro.HMProfile profile)
        {
            if (profile == null) return;

            // Triggers to zero FIRST. The two setters clamp against each
            // other over a shared axis budget, so seeding sticks against a
            // leftover trigger count silently drops the last stick: a
            // stick-only passthrough layout wanting four sticks lands on
            // three while two triggers are still on the books. The config's
            // own ResetToDefaults and the page's apply both order it this way
            // for this reason.
            var rows = HMaestroProfileCatalog.RowsOf(profile);
            target.TriggerCount = 0;
            target.ThumbstickCount = rows.Sticks.Length;
            target.TriggerCount = rows.Triggers.Length;
            target.PovCount = profile.HasHat ? 1 : 0;
            int buttons = profile.ButtonCount;
            // The switch-pro descriptor declares 16 buttons (report 0x3F).
            // Only the role-mapped 14 reach the wire through the SDK packer.
            // Rows past the lettered count would map input onto dead wire,
            // so the whole surface (grid, SOCD, macros, Step 3 bounds)
            // clamps here at the sync seam.
            //
            // The count is PER PROFILE. Switch 2 Pro role-maps 21, and
            // clamping it to the original's 14 put Home, Capture, GR, GL
            // and C past the end of every raw surface, so they could not
            // be mapped at all.
            // AUTHORITATIVE, not a Min against profile.ButtonCount. The
            // lettered count is what the profile's descriptor actually
            // role-maps, verified against it: switch-pro declares 16 button
            // bits of which 14 are role-mapped, and switch2-pro
            // declares USAGE_MIN 1 / USAGE_MAX 21 / REPORT_COUNT 21 with
            // every one role-mapped. Taking a Min let a low SDK-reported
            // count silently truncate the surface, which is how Capture,
            // GR, GL and C went missing from the Switch 2 Pro grid.
            if (MacroButtonNames.IsNintendoLetteredProfile(profile.Id))
                buttons = MacroButtonNames.NintendoLetteredCountFor(profile.Id);
            // Valve profiles declare next to nothing in their HID descriptor
            // (the 2015 pad and the Deck persona 0 axes / 0 buttons, the
            // 2026 pad 3 / 3), because the real shape of each device lives
            // in its extended report. The canonical wire table is the
            // authority for these, the same way it is for Nintendo.
            if (MacroButtonNames.IsValveLetteredProfile(profile.Id))
            {
                // Triggers to zero FIRST, for the same reason the seed above
                // does it: the two setters clamp against each other over one
                // axis budget, and this re-seed can raise the stick count.
                target.TriggerCount = 0;
                target.ThumbstickCount = Models2D.NintendoPreviewMap.StickCount(profile.Id);
                target.TriggerCount = Models2D.NintendoPreviewMap.TriggerCount(profile.Id);
                target.PovCount = Models2D.NintendoPreviewMap.DPadIsHat(profile.Id) ? 1 : 0;
                buttons = Models2D.NintendoPreviewMap.ButtonCount(profile.Id);
            }
            target.ButtonCount = buttons;
            // A preset picked now sends its controls the way the device does,
            // and its own report with it.
            target.AxesThatCountDown = HMaestroProfileCatalog.AxesThatCountDownOn(profile);
            target.KeepsPresetReport = true;
            target.ForceFeedbackEnabled = HMaestroVirtualController.DescriptorHasPidFfbBlock(profile.DescriptorHex);
        }

        /// <summary>
        /// HIDMaestro profile list for the current category, filtered for the
        /// PadPage profile picker dropdown. Empty for MIDI / KeyboardMouse
        /// slots which don't use HIDMaestro.
        /// </summary>
        public System.Collections.Generic.IReadOnlyList<HIDMaestro.HMProfile> AvailableProfiles =>
            _outputType switch
            {
                VirtualControllerType.Xbox => HMaestroProfileCatalog.XboxProfiles,
                VirtualControllerType.PlayStation => HMaestroProfileCatalog.PlayStationProfiles,
                VirtualControllerType.Nintendo => HMaestroProfileCatalog.NintendoProfiles,
                VirtualControllerType.Extended => HMaestroProfileCatalog.ExtendedProfiles,
                _ => System.Array.Empty<HIDMaestro.HMProfile>()
            };

        /// <summary>One entry of the Preset picker: a profile's id and the
        /// name PadForge shows for it (<see cref="HMaestroProfileCatalog.DisplayName"/>),
        /// which is also its spoken name. A change of language renames the
        /// entry in place: the closed picker shows its picked entry, and a
        /// list made again left it holding the old entry with the old
        /// language's name. Equal by id, so a list made again for a new set
        /// of profiles keeps the pick.</summary>
        public sealed class PresetChoice : ObservableObject
        {
            private string _name;
            public string Id { get; init; }
            public string Name
            {
                get => _name;
                set => SetProperty(ref _name, value);
            }
            public override string ToString() => Name;
            public override bool Equals(object obj) => obj is PresetChoice o
                && string.Equals(o.Id, Id, System.StringComparison.OrdinalIgnoreCase);
            public override int GetHashCode() => System.StringComparer.OrdinalIgnoreCase.GetHashCode(Id ?? string.Empty);
        }

        private System.Collections.Generic.IReadOnlyList<HIDMaestro.HMProfile> _presetChoicesFrom;
        private string _presetChoicesCulture;
        private PresetChoice[] _presetChoices;

        /// <summary><see cref="AvailableProfiles"/> as the Preset picker lists
        /// them, made again when the list changes and renamed in place when
        /// the language changes, and raised with both.</summary>
        public System.Collections.Generic.IReadOnlyList<PresetChoice> PresetChoices
        {
            get
            {
                var profiles = AvailableProfiles;
                string culture = System.Globalization.CultureInfo.CurrentUICulture.Name;
                if (_presetChoices == null || !ReferenceEquals(_presetChoicesFrom, profiles))
                {
                    var choices = new PresetChoice[profiles.Count];
                    for (int i = 0; i < choices.Length; i++)
                        choices[i] = new PresetChoice { Id = profiles[i].Id, Name = HMaestroProfileCatalog.DisplayName(profiles[i]) };
                    _presetChoices = choices;
                    _presetChoicesFrom = profiles;
                    _presetChoicesCulture = culture;
                }
                else if (!string.Equals(_presetChoicesCulture, culture, System.StringComparison.Ordinal))
                {
                    for (int i = 0; i < _presetChoices.Length; i++)
                        _presetChoices[i].Name = HMaestroProfileCatalog.DisplayName(profiles[i]);
                    _presetChoicesCulture = culture;
                }
                return _presetChoices;
            }
        }

        /// <summary>
        /// True when the slot's category uses an HIDMaestro profile (Xbox /
        /// PlayStation / Nintendo / Extended). The header's Preset shows for
        /// such a slot.
        /// </summary>
        public bool HasHMaestroProfileBar =>
            _outputType == VirtualControllerType.Xbox
            || _outputType == VirtualControllerType.PlayStation
            || _outputType == VirtualControllerType.Nintendo
            || _outputType == VirtualControllerType.Extended;

        private string _typeInstanceLabel = "1";
        /// <summary>Per-type instance number label (e.g., "1", "2"). Set by RefreshNavControllerItems.</summary>
        public string TypeInstanceLabel
        {
            get => _typeInstanceLabel;
            set => SetProperty(ref _typeInstanceLabel, value);
        }

        /// <summary>Localized virtual-controller type name (Xbox / PlayStation /
        /// Extended / Keyboard+Mouse / MIDI). Consolidated from the per-type
        /// Strings so the tier-1 header can render it as one Run beside the
        /// instance token on a shared text baseline (the two used to be separate
        /// TextBlocks, and the #N sat low). Re-raised on OutputType and culture
        /// changes.</summary>
        public string OutputTypeDisplayName => _outputType switch
        {
            VirtualControllerType.Xbox => Strings.Instance.ControllerType_Xbox,
            VirtualControllerType.PlayStation => Strings.Instance.ControllerType_PlayStation,
            VirtualControllerType.Nintendo => Strings.Instance.ControllerType_Nintendo,
            VirtualControllerType.Extended => Strings.Instance.ControllerType_Extended,
            VirtualControllerType.KeyboardMouse => Strings.Instance.ControllerType_KeyboardMouse,
            VirtualControllerType.Midi => Strings.Instance.ControllerType_MIDI,
            VirtualControllerType.Vr => Strings.Instance.ControllerType_VR,
            _ => string.Empty
        };

        /// <summary>The name the slot's Preset chip shows on its Pad page: the
        /// HIDMaestro profile for an Xbox, PlayStation, Nintendo or Extended
        /// slot, the input halves for a Keyboard + Mouse slot, and the type
        /// name for MIDI and VR, which have no Preset. The sidebar and
        /// Home cards print it (discussion #543). Raised wherever one of
        /// those inputs changes: ProfileId, OutputType, the Keyboard + Mouse
        /// halves and the culture.</summary>
        /// <remarks>Read by RefreshSlotSummaryProperties on the 30 Hz
        /// dashboard lane, so the lookups are index loops that allocate
        /// nothing, the reason that lane dropped LINQ (AnyOnlineMatch).</remarks>
        public string PresetDisplayName
        {
            get
            {
                if (_outputType == VirtualControllerType.KeyboardMouse)
                {
                    string mode = KbmSurfaces;
                    var options = KbmConfig?.AvailableKbmSurfaces;
                    for (int i = 0; options != null && i < options.Count; i++)
                    {
                        if (string.Equals(options[i].Value, mode, System.StringComparison.Ordinal))
                            return options[i].Name;
                    }
                    return OutputTypeDisplayName;
                }
                if (HasHMaestroProfileBar)
                {
                    // Null falls back to the category default, the same rule
                    // CreateVirtualController applies.
                    string id = string.IsNullOrEmpty(_profileId)
                        ? PadForge.Common.Input.InputManager.GetDefaultProfileId(_outputType)
                        : _profileId;
                    var profiles = AvailableProfiles;
                    for (int i = 0; profiles != null && i < profiles.Count; i++)
                    {
                        var profile = profiles[i];
                        if (string.Equals(profile.Id, id, System.StringComparison.OrdinalIgnoreCase))
                        {
                            string name = HMaestroProfileCatalog.DisplayName(profile);
                            return string.IsNullOrEmpty(name) ? OutputTypeDisplayName : name;
                        }
                    }
                }
                return OutputTypeDisplayName;
            }
        }

        // ═══════════════════════════════════════════════
        //  Extended per-slot configuration
        // ═══════════════════════════════════════════════

        private ExtendedSlotConfig _extendedConfig = new();

        /// <summary>
        /// The controller's layout: its counts of sticks, triggers, hats and
        /// buttons, and on an Extended controller what Customize changes. Always
        /// present. A Nintendo controller has the counts of its preset, and any
        /// other type but Extended reads none of it.
        /// </summary>
        public ExtendedSlotConfig ExtendedConfig
        {
            get => _extendedConfig;
            set
            {
                // Detach only when the instance actually changes. SetProperty
                // returns false on reference equality, so assigning the same
                // instance back unsubscribed and never resubscribed, leaving
                // the view model deaf to its own config. The device-config
                // property two screens down already reads this way.
                var previous = _extendedConfig;
                if (!SetProperty(ref _extendedConfig, value)) return;
                if (previous != null)
                    previous.PropertyChanged -= OnExtendedConfigPropertyChanged;
                if (value != null)
                    value.PropertyChanged += OnExtendedConfigPropertyChanged;
            }
        }

        /// <summary>What the settings file and a profile keep of the
        /// controller's layout, or null for nothing. A Nintendo controller's
        /// counts are its preset's, so only the axes it names are worth an
        /// entry.</summary>
        internal ExtendedSlotConfigData ExtendedConfigToStore(int slotIndex)
            => OutputType == VirtualControllerType.Extended
                || (OutputType == VirtualControllerType.Nintendo && ExtendedConfig.AxesThatCountDown.Length > 0)
                ? ExtendedConfig.ToStored(slotIndex) : null;

        /// <summary>Takes the entry a settings file or a profile holds for the
        /// controller, null where it holds none. A Nintendo controller takes the
        /// axes from it and no counts. Without an entry it names none: it was
        /// saved through 7.0.0, or its preset has none.</summary>
        internal void TakeStoredExtendedConfig(ExtendedSlotConfigData stored)
        {
            if (OutputType == VirtualControllerType.Nintendo)
                ExtendedConfig.AxesThatCountDown = stored?.AxesThatCountDown;
            else if (OutputType == VirtualControllerType.Extended && stored != null)
                ExtendedConfig.TakeStored(stored, HMaestroProfileCatalog.GetProfileById(ProfileId));
        }

        private void OnExtendedConfigPropertyChanged(object sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            // When Extended config changes (counts), rebuild dynamic collections
            if (OutputType == VirtualControllerType.Extended)
            {
                switch (e.PropertyName)
                {
                    case nameof(ExtendedSlotConfig.ThumbstickCount):
                    case nameof(ExtendedSlotConfig.TriggerCount):
                        ResetDeadZoneSettings();
                        RebuildMappings();
                        RebuildStickConfigs();
                        RebuildTriggerConfigs();
                        break;
                    case nameof(ExtendedSlotConfig.PovCount):
                        RebuildMappings();
                        break;
                    case nameof(ExtendedSlotConfig.ButtonCount):
                        RebuildMappings();
                        SyncMacroButtonStyle();
                        break;
                }
                // Bass Shakers rides the PID force feedback lane (#236): the
                // group follows the force feedback the controller has, which
                // these decide together.
                if (e.PropertyName is nameof(ExtendedSlotConfig.ThumbstickCount) or nameof(ExtendedSlotConfig.TriggerCount)
                    or nameof(ExtendedSlotConfig.PovCount) or nameof(ExtendedSlotConfig.ButtonCount)
                    or nameof(ExtendedSlotConfig.ForceFeedbackEnabled) or nameof(ExtendedSlotConfig.KeepsPresetReport)
                    or nameof(ExtendedSlotConfig.Customize))
                    RefreshRumbleAudioTabGate();
            }
        }

        // ═══════════════════════════════════════════════
        //  PlayStation per-slot configuration
        //  Drives the Adaptive Triggers and Lighting groups.
        //  Meaningful only when OutputType == PlayStation AND the
        //  active profile has the relevant capability (DualSense /
        //  DualSense Edge for adaptive triggers; DS4 / DualSense /
        //  DualSense Edge for lighting). Tab visibility gates the
        //  UI surface; the storage instance is always present so XML
        //  round-trip and profile-switch flows stay symmetrical with
        //  ExtendedConfig.
        // ═══════════════════════════════════════════════

        // Per-(slot, device) Lighting group configs. The Lighting group is
        // per-device (parallel to PadSetting): different physical devices
        // mapped to the same slot can have different lightbar mode,
        // colors, palette, audio response, etc. Macro lightbar actions
        // fan out across every entry here so multiple DualSenses on one
        // slot move together while each renders its own personality
        // (palette, colors) for the new mode.
        //
        // <c>_deviceConfig</c> below is a reference to the
        // SelectedMappedDevice's entry in this dictionary, swapped on
        // device change so the Lighting group's bindings re-resolve.
        // ConcurrentDictionary so the polling thread (which iterates this
        // every dispatch tick + every macro lightbar action) doesn't race
        // with UI-thread mutations from device-map changes / settings
        // load. Iteration on ConcurrentDictionary never throws
        // InvalidOperationException, which is the property relied on here.
        // It is NOT a moment-in-time snapshot: the enumerator may or may not
        // observe concurrent writes, so a consumer that needs a stable view
        // must copy first (round 34 corrected this comment, which overclaimed
        // the guarantee and would justify code that does not hold).
        private readonly System.Collections.Concurrent.ConcurrentDictionary<Guid, DeviceSlotConfig> _perDeviceSlotConfigs = new();

        /// <summary>Moves a per-device slot config to a device's new
        /// identity after an adoption re-key (round eight, R13). The
        /// INSTANCE moves rather than being copied, so effect-dispatcher
        /// subscriptions anchored to it stay valid. No-op when the old
        /// key is absent. When the new key ALREADY holds a config that
        /// entry is the newer truth and the old instance is dropped, so
        /// subscriptions anchored to the dropped one do not survive: the
        /// destination-wins policy matches the UserSetting migration's,
        /// and the loss is bounded to a collision that only an orphaned
        /// entry can produce.</summary>
        internal void RekeyDeviceConfig(Guid oldGuid, Guid newGuid)
        {
            if (oldGuid == Guid.Empty || newGuid == Guid.Empty || oldGuid == newGuid) return;
            if (!_perDeviceSlotConfigs.TryRemove(oldGuid, out var cfg)) return;
            if (_perDeviceSlotConfigs.TryAdd(newGuid, cfg)) return;
            // Destination wins, so cfg is dropped. When the tab was bound to
            // the instance being dropped it has to move to the winner, the
            // same rebind RemoveDeviceConfig performs: without it the
            // Lighting and Audio groups keep editing an object nothing reads.
            if (ReferenceEquals(_deviceConfig, cfg))
                DeviceConfig = _perDeviceSlotConfigs.TryGetValue(newGuid, out var kept)
                    ? kept : _emptyDeviceConfigSentinel;
        }
        private DeviceSlotConfig _deviceConfig = new();
        /// <summary>Throwaway config bound while this slot has no selected
        /// device, so UI edits and profile applies land somewhere harmless
        /// instead of on a real device's config.
        ///
        /// <para>PER INSTANCE, not static. A single shared instance was
        /// bound by EVERY deviceless slot at once, and
        /// SettingsService.ApplyDeviceSlotConfigs writes
        /// padVm.DeviceConfig unconditionally, so applying a profile stamped
        /// one slot's anchor lighting / adaptive-trigger state into the
        /// object every other deviceless slot was also showing and editing
        /// (round 34).</para></summary>
        private readonly DeviceSlotConfig _emptyDeviceConfigSentinel = new();

        /// <summary>Per-(slot, device) Lighting group configs keyed by
        /// physical device InstanceGuid. Always populated for every
        /// mapped device; the empty Guid key holds a fallback used
        /// before any device is mapped.</summary>
        public IReadOnlyDictionary<Guid, DeviceSlotConfig> PerDeviceSlotConfigs
            => _perDeviceSlotConfigs;

        /// <summary>The Lighting group's currently-bound config. It
        /// references the SelectedMappedDevice's entry in
        /// <see cref="PerDeviceSlotConfigs"/>. The setter accepts
        /// any config (used by load paths to seed the dictionary
        /// before SelectedMappedDevice is set). On swap, the forwarder
        /// re-attaches its PropertyChanged subscription so listeners
        /// of <see cref="ActiveDeviceConfigPropertyChanged"/>
        /// keep receiving events from whichever per-device config is
        /// currently bound.</summary>
        public DeviceSlotConfig DeviceConfig
        {
            get => _deviceConfig;
            set
            {
                var old = _deviceConfig;
                value ??= new();
                // The Key Colors card edits the bound config too (#557). It
                // lets go before the change notice, whose page handler
                // attaches it to the new device's config and lights. A swap
                // no page sees leaves it detached, never on the old config.
                if (!ReferenceEquals(old, value))
                {
                    KeyColors.Detach();
                    LedStrips.Detach();
                }
                if (SetProperty(ref _deviceConfig, value))
                {
                    if (old != null) old.PropertyChanged -= OnActiveDeviceConfigPropertyChanged;
                    if (_deviceConfig != null) _deviceConfig.PropertyChanged += OnActiveDeviceConfigPropertyChanged;
                    OnPropertyChanged(nameof(SelectedDevicePlaysHaptics));
                    // The EQ grid is the other thing anchored to this object
                    // (#347). It holds decoded rows from whichever config was
                    // bound, and a row edit re-encodes ALL of them back into
                    // whichever config is bound NOW, so a swap without a
                    // rebuild does not merely display the outgoing device's
                    // EQ, it writes it onto the incoming one on the next
                    // keystroke. The refresh lives HERE rather than at the
                    // callers for the same reason the subscription swap does:
                    // the device switch is one of four replacement paths (slot
                    // delete, uncreated-slot clear and the sentinel bind are
                    // the others) and only that one used to rebuild.
                    RefreshEqBands();
                }
            }
        }

        /// <summary>Forwards PropertyChanged from the currently-bound
        /// <see cref="DeviceConfig"/> regardless of which
        /// per-device entry the anchor points at. Subscribers attach to
        /// this rather than to the inner config so the subscription
        /// follows the anchor across SelectedMappedDevice swaps.</summary>
        public event System.ComponentModel.PropertyChangedEventHandler ActiveDeviceConfigPropertyChanged;

        private void OnActiveDeviceConfigPropertyChanged(object sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            // A profile apply, a paste or a copy writes the equalizer bands into
            // the SAME config instance the grid rows were decoded from, so the
            // anchor reference never changes and the setter's rebuild never
            // fires. The rows then still hold the OUTGOING bands and the next row
            // edit re-encodes them over the ones just loaded, which is the
            // clobber the setter's rebuild exists to prevent, arriving through a
            // door it does not watch. Rebuild on the value change too, skipping
            // the echo of our own push so a keystroke never tears its own grid.
            if (!_pushingEqBands
                && e?.PropertyName == nameof(DeviceSlotConfig.AudioEqBands)
                && ReferenceEquals(sender, _deviceConfig))
                RefreshEqBands();
            if (e?.PropertyName is nameof(DeviceSlotConfig.AudioPersonaHapticsEnabled)
                or nameof(DeviceSlotConfig.AudioPersonaHapticsOff))
                OnPropertyChanged(nameof(SelectedDevicePlaysHaptics));
            ActiveDeviceConfigPropertyChanged?.Invoke(sender, e);
        }

        /// <summary>Returns the per-device lighting config for the given
        /// device, creating a fresh default entry if none exists yet.
        /// Used by macro fan-out and the polling-thread synthesizer to
        /// resolve a specific (slot, device) config.</summary>
        public DeviceSlotConfig GetOrCreateDeviceConfig(Guid deviceGuid)
        {
            if (deviceGuid == Guid.Empty)
                return _deviceConfig;
            return _perDeviceSlotConfigs.GetOrAdd(deviceGuid, _ => new DeviceSlotConfig());
        }

        /// <summary>Non-creating read of a device's config. For provider
        /// lambdas that run on audio/worker threads: a miss means "not
        /// this slot", and materializing a default entry from a reader
        /// would race EnsureDeviceSlotConfigsForMappedDevices.</summary>
        public DeviceSlotConfig PeekDeviceConfig(Guid deviceGuid)
            => deviceGuid != Guid.Empty
               && _perDeviceSlotConfigs.TryGetValue(deviceGuid, out var cfg)
                ? cfg : null;

        /// <summary>Ensures the per-device dictionary has an entry for
        /// every currently-mapped device. Newly-mapped devices get a
        /// fresh default config — the user customizes each device's
        /// Lighting group independently. Called by the input service
        /// after MappedDevices changes.</summary>
        public void EnsureDeviceSlotConfigsForMappedDevices()
        {
            foreach (var dev in MappedDevices)
            {
                if (dev.InstanceGuid == Guid.Empty) continue;
                _perDeviceSlotConfigs.GetOrAdd(dev.InstanceGuid, _ => new DeviceSlotConfig());
            }
        }

        /// <summary>Drops the per-device config of every device that is no
        /// longer assigned to this slot. The dictionary is keyed by device
        /// guid and nothing removed entries: unassigning a DualSense left
        /// its crossfeed, limiter and EQ in here, and the next assignment
        /// of the same pad found them through GetOrAdd and showed them as
        /// if the user had set them again (owner report 2026-08-25). An
        /// assigned device's config is per-assignment state and leaves
        /// with the assignment. Offline is not unassigned: the caller
        /// passes the slot's UserSetting guids, never its online set.
        /// The anchor (empty guid) is reset only when it was bound to a
        /// dropped config, so the tab never keeps editing an orphan.</summary>
        public int PruneDeviceSlotConfigsToAssigned(IEnumerable<Guid> assignedGuids)
        {
            var keep = new HashSet<Guid>(assignedGuids ?? Array.Empty<Guid>());
            int removed = 0;
            foreach (var key in _perDeviceSlotConfigs.Keys)
            {
                if (key == Guid.Empty || keep.Contains(key)) continue;
                if (RemoveDeviceConfig(key)) removed++;
            }
            return removed;
        }

        /// <summary>Removes one device's per-device config, rebinding the
        /// per-device groups to the empty sentinel when that config was the bound one.
        /// Returns false when there was nothing to remove.</summary>
        public bool RemoveDeviceConfig(Guid deviceGuid)
        {
            if (deviceGuid == Guid.Empty) return false;
            if (!_perDeviceSlotConfigs.TryRemove(deviceGuid, out var dropped)) return false;
            if (ReferenceEquals(_deviceConfig, dropped))
                DeviceConfig = _emptyDeviceConfigSentinel;
            return true;
        }

        /// <summary>Switches the Lighting group's bound config to the
        /// device with the given InstanceGuid, creating an entry if
        /// missing. Called by SelectedMappedDevice change.</summary>
        private void BindDeviceConfigForDevice(Guid deviceGuid)
        {
            DeviceSlotConfig target;
            if (deviceGuid == Guid.Empty)
            {
                // No device selected — bind a sentinel so the UI doesn't
                // mutate any device's config inadvertently.
                target = _emptyDeviceConfigSentinel;
            }
            else
            {
                target = GetOrCreateDeviceConfig(deviceGuid);
            }
            if (!ReferenceEquals(_deviceConfig, target))
                DeviceConfig = target;
        }

        // ═══════════════════════════════════════════════
        //  MIDI per-slot configuration
        // ═══════════════════════════════════════════════

        private MidiSlotConfig _midiConfig = new();

        /// <summary>
        /// Per-slot MIDI configuration (port, channel, CC/note mappings).
        /// Always present — only meaningful when OutputType == Midi.
        /// </summary>
        public MidiSlotConfig MidiConfig
        {
            get => _midiConfig;
            set => SetProperty(ref _midiConfig, value ?? new());
        }

        private bool _isLegacyMidi;

        /// <summary>True while the legacy MIDI API runs MIDI slots. The MIDI
        /// bar then shows its output-port picker, since that API sends to an
        /// existing port instead of creating one. MainWindow sets it from
        /// the Settings card's refresh.</summary>
        public bool IsLegacyMidi
        {
            get => _isLegacyMidi;
            set => SetProperty(ref _isLegacyMidi, value);
        }

        // ═══════════════════════════════════════════════
        //  KBM per-slot configuration (discussion #205)
        // ═══════════════════════════════════════════════

        private KbmSlotConfig _kbmConfig = new();

        /// <summary>
        /// Per-slot keyboard + mouse configuration (SOCD / Snap Tap).
        /// Always present. Only meaningful when OutputType == KeyboardMouse.
        /// </summary>
        public KbmSlotConfig KbmConfig
        {
            get => _kbmConfig;
            set => SetProperty(ref _kbmConfig, value ?? new());
        }

        /// <summary>The Keyboard + Mouse surface mode, forwarded from
        /// <see cref="KbmConfig"/> for the card's dropdown (#408).
        ///
        /// <para>The UI binds THIS rather than KbmConfig.Surfaces so nothing
        /// has to subscribe to the config instance, and every apply leg
        /// mutates that instance in place rather than raising anything the
        /// chip is bound to. The forwarder plus NotifyKbmSurfacesChanged is
        /// what carries a load, a paste or a profile switch to the view.</para></summary>
        public string KbmSurfaces
        {
            get => _kbmConfig?.Surfaces ?? KbmSlotConfig.DefaultSurfaces;
            set
            {
                // A null or empty write is NEVER a user pick. It is what a
                // Selector pushes back through a TwoWay SelectedValue binding
                // when it resolves before its ItemsSource is populated, which
                // happens on every load of a slot that already had a mode.
                // Accepting it let KbmSlotConfig coerce the stored value to
                // Both, the autosave wrote that, and the slot forgot the
                // preset. Same shape as the negative index the Remote Link
                // identity picker pushed back on a culture change.
                if (string.IsNullOrEmpty(value)) return;

                var cfg = _kbmConfig;
                if (cfg == null || cfg.Surfaces == value) return;
                cfg.Surfaces = value;
                NotifyKbmSurfacesChanged();
            }
        }

        /// <summary>Re-reads the surface mode after something OTHER than the
        /// dropdown wrote it, a profile apply or a settings load, and
        /// re-filters the table so hidden halves disappear without waiting
        /// for the next keystroke.</summary>
        public void NotifyKbmSurfacesChanged()
        {
            OnPropertyChanged(nameof(KbmSurfaces));
            OnPropertyChanged(nameof(PresetDisplayName));
            OnPropertyChanged(nameof(KbmSocdEditorVisible));
            OnPropertyChanged(nameof(KbmSurfaceScopeVisible));
            // The device pickers follow the halves the mode leaves on, and
            // the table hides what a picked device cannot send.
            OnPropertyChanged(nameof(KbmKeyboardDevice));
            OnPropertyChanged(nameof(KbmMouseDevice));
            OnPropertyChanged(nameof(KbmKeyboardDeviceVisible));
            OnPropertyChanged(nameof(KbmMouseDeviceVisible));
            OnPropertyChanged(nameof(KbmKeyboardCapabilities));
            OnPropertyChanged(nameof(KbmMouseCapabilities));
            // A mode that hides the scope box has to retire the scope with it,
            // or the box comes back later still narrowed to a half that is now
            // the only half.
            if (!KbmSurfaceScopeVisible && _mappingSurfaceScope != "All")
            {
                _mappingSurfaceScope = "All";
                OnPropertyChanged(nameof(MappingSurfaceScope));
            }
            ApplyMappingPickerFilter();
        }

        /// <summary>The keyboard half's device (HIDMaestro 1.12.0), forwarded
        /// from <see cref="KbmConfig"/> for the device bar, for the reason
        /// <see cref="KbmSurfaces"/> is forwarded.</summary>
        public string KbmKeyboardDevice
        {
            get => _kbmConfig?.KeyboardDevice ?? KbmSlotConfig.WindowsInput;
            set
            {
                // A null write is a picker artifact, never a user pick
                // (KbmSlotConfig.KeyboardDevice).
                if (value == null) return;
                var cfg = _kbmConfig;
                if (cfg == null || cfg.KeyboardDevice == value) return;
                cfg.KeyboardDevice = value;
                NotifyKbmSurfacesChanged();
            }
        }

        /// <summary>The mouse half's device, the twin of
        /// <see cref="KbmKeyboardDevice"/>.</summary>
        public string KbmMouseDevice
        {
            get => _kbmConfig?.MouseDevice ?? KbmSlotConfig.WindowsInput;
            set
            {
                if (value == null) return;
                var cfg = _kbmConfig;
                if (cfg == null || cfg.MouseDevice == value) return;
                cfg.MouseDevice = value;
                NotifyKbmSurfacesChanged();
            }
        }

        /// <summary>The keyboard picker shows while the slot drives its
        /// keyboard half.</summary>
        public bool KbmKeyboardDeviceVisible => _kbmConfig?.KeyboardEnabled ?? true;

        /// <summary>The mouse picker shows while the slot drives its mouse
        /// half.</summary>
        public bool KbmMouseDeviceVisible => _kbmConfig?.MouseEnabled ?? true;

        /// <summary>What the picked keyboard can send, as short labels for
        /// the device bar. Empty on Windows input.</summary>
        public IReadOnlyList<string> KbmKeyboardCapabilities
        {
            get
            {
                var caps = KbmDeviceCatalog.CapsOf(_kbmConfig?.KeyboardDevice);
                if (caps == null || !caps.HasKeyboard) return Array.Empty<string>();
                var s = Strings.Instance;
                var list = new List<string>(3)
                {
                    caps.NKeyRollover
                        ? s.Pad_Kbm_Caps_KeysAtOnceAny
                        : string.Format(s.Pad_Kbm_Caps_KeysAtOnce_Format, caps.KeyArraySlots),
                };
                if (caps.HasConsumer) list.Add(s.Pad_Kbm_Caps_MediaKeys);
                if (caps.HasKeyboardLeds) list.Add(s.Pad_Kbm_Caps_LockLights);
                return list;
            }
        }

        /// <summary>What the picked mouse can send, the twin of
        /// <see cref="KbmKeyboardCapabilities"/>.</summary>
        public IReadOnlyList<string> KbmMouseCapabilities
        {
            get
            {
                var caps = KbmDeviceCatalog.CapsOf(_kbmConfig?.MouseDevice);
                if (caps == null || !caps.HasMouse) return Array.Empty<string>();
                var s = Strings.Instance;
                var list = new List<string>(3) { string.Format(s.Pad_Kbm_Caps_Buttons_Format, caps.MouseButtonCount) };
                if (caps.HasWheel) list.Add(s.Pad_Kbm_Caps_Wheel);
                if (caps.HasPan) list.Add(s.Pad_Kbm_Caps_TiltWheel);
                return list;
            }
        }

        // ═══════════════════════════════════════════════
        //  #1: Multi-device selection within a slot
        // ═══════════════════════════════════════════════

        /// <summary>
        /// Info about a single physical device mapped to this virtual controller slot.
        /// </summary>
        public class MappedDeviceInfo : ObservableObject
        {
            private string _name = "Unknown";
            private Guid _instanceGuid;
            private bool _isOnline;

            /// <summary>Whether the device reports a battery: a charge from
            /// 0 up (<see cref="SetBattery"/>).</summary>
            public bool HasBattery => _batteryPercent >= 0;

            /// <summary>Whether anything stands after the device's name on
            /// its pill: the mark of a Bluetooth link or a battery.</summary>
            public bool HasLinkOrBattery => HasBattery || HasTransportGlyph;

            private string _transportGlyph = string.Empty;

            /// <summary>Segoe MDL2 transport glyph for the crucible card
            /// roster (#175 competitor item 9): Bluetooth links carry E702,
            /// wired stays unmarked (the quiet default).</summary>
            public string TransportGlyph
            {
                get => _transportGlyph;
                set
                {
                    if (SetProperty(ref _transportGlyph, value ?? string.Empty))
                    {
                        OnPropertyChanged(nameof(HasTransportGlyph));
                        OnPropertyChanged(nameof(IsBluetooth));
                        OnPropertyChanged(nameof(HasLinkOrBattery));
                    }
                }
            }

            public bool HasTransportGlyph => !string.IsNullOrEmpty(_transportGlyph);

            /// <summary>Whether the device is linked over Bluetooth, the one
            /// link that is marked: a wired one stays unmarked.</summary>
            public bool IsBluetooth => HasTransportGlyph;

            private bool _isSending;

            /// <summary>Whether the device is sending input now: the small
            /// light beside its name (Common.Input.InputActivity).</summary>
            public bool IsSending
            {
                get => _isSending;
                set => SetProperty(ref _isSending, value);
            }

            private int _batteryPercent = -1;
            private bool _batteryCharging;
            private bool _batteryLow;

            /// <summary>The charge from 0 to 100, or -1 while the device
            /// reports no battery. The meter draws it.</summary>
            public int BatteryPercent => _batteryPercent;

            public bool BatteryCharging => _batteryCharging;

            /// <summary>Whether the charge is at or under the level Settings
            /// names for a low battery, and not charging.</summary>
            public bool BatteryLow => _batteryLow;

            /// <summary>The battery for a screen reader: its level, and that
            /// it is low or charging when it is.</summary>
            public string BatterySpoken => _batteryPercent < 0 ? string.Empty
                : string.Format(_batteryLow ? Strings.Instance.Home_Battery_Low_Format
                    : _batteryCharging ? Strings.Instance.Home_Battery_Charging_Format
                    : Strings.Instance.Home_FirstRun_Battery_Format, BatteryText);

            /// <summary>Has the spoken battery read again: the language
            /// changed.</summary>
            internal void RaiseWords()
            {
                OnPropertyChanged(nameof(BatterySpoken));
                OnPropertyChanged(nameof(TypeName));
            }

            /// <summary>Sets every battery fact from one reading:
            /// <paramref name="lowAt"/> is the level Settings names.</summary>
            public void SetBattery(int percent, bool charging, int lowAt)
            {
                if (percent < 0)
                {
                    percent = -1;
                    charging = false;
                }
                bool low = percent >= 0 && !charging && percent <= lowAt;
                bool moved = false;
                bool had = HasBattery;
                if (_batteryPercent != percent) { _batteryPercent = percent; OnPropertyChanged(nameof(BatteryPercent)); moved = true; }
                if (_batteryCharging != charging) { _batteryCharging = charging; OnPropertyChanged(nameof(BatteryCharging)); moved = true; }
                if (_batteryLow != low) { _batteryLow = low; OnPropertyChanged(nameof(BatteryLow)); moved = true; }
                BatteryText = percent >= 0 ? $"{percent}%" : string.Empty;
                if (had != HasBattery)
                {
                    OnPropertyChanged(nameof(HasBattery));
                    OnPropertyChanged(nameof(HasLinkOrBattery));
                }
                if (moved) OnPropertyChanged(nameof(BatterySpoken));
            }

            private string _typeGlyph = "\uE7FC";

            /// <summary>Segoe MDL2 device-class glyph for the crucible card
            /// roster (#175): keyboards read as keyboards, mice as mice.
            /// Sourced from DeviceTypeGlyph.For. Defaults to the controller
            /// glyph until InputService resolves the device.</summary>
            public string TypeGlyph
            {
                get => _typeGlyph;
                set => SetProperty(ref _typeGlyph, value ?? "\uE7FC");
            }

            private System.Windows.Media.Geometry _typeShape;

            /// <summary>The line drawing a wheel or a joystick shows in place
            /// of a glyph (DeviceTypeGlyph.ShapeFor), or null. Its
            /// <see cref="TypeGlyph"/> is empty then.</summary>
            public System.Windows.Media.Geometry TypeShape
            {
                get => _typeShape;
                set => SetProperty(ref _typeShape, value);
            }

            private string _typeKey = string.Empty;

            /// <summary>The kind of device, as the Devices page keys it
            /// ("Gamepad", "Wheel"). The list's head names it under the
            /// device (<see cref="TypeName"/>).</summary>
            public string TypeKey
            {
                get => _typeKey;
                set
                {
                    if (SetProperty(ref _typeKey, value ?? string.Empty)) OnPropertyChanged(nameof(TypeName));
                }
            }

            /// <summary>The kind of device in words: "Gamepad", "Wheel",
            /// "Keyboard".</summary>
            public string TypeName => Common.DeviceTypeGlyph.NameFor(_typeKey);

            public string Name
            {
                get => _name;
                set => SetProperty(ref _name, value);
            }

            public Guid InstanceGuid
            {
                get => _instanceGuid;
                set => SetProperty(ref _instanceGuid, value);
            }

            /// <summary>Per-device connect state, the same ud.IsOnline truth
            /// the card's "N connected" count reads (#175 phase 2 item 14).
            /// Refreshed every dashboard tick in RefreshSlotSummaryProperties
            /// from the same device snapshot as that count, so an offline
            /// roster line dims instead of rendering full-brightness cold.</summary>
            public bool IsOnline
            {
                get => _isOnline;
                set => SetProperty(ref _isOnline, value);
            }

            private string _batteryText = string.Empty;

            /// <summary>"78%" while the device reports a battery, empty
            /// otherwise (issue #167). Refreshed on the UI timer's slow lane.</summary>
            public string BatteryText
            {
                get => _batteryText;
                set => SetProperty(ref _batteryText, value ?? string.Empty);
            }

            public override string ToString() => Name;
        }

        /// <summary>All physical devices currently mapped to this slot.</summary>
        public ObservableCollection<MappedDeviceInfo> MappedDevices { get; } = new();

        // ═══════════════════════════════════════════════
        //  Assignment offer (Settings > Assignment Prompts)
        // ═══════════════════════════════════════════════

        private Guid _assignOfferGuid;
        private string _assignOfferText = string.Empty;

        /// <summary>The device the pad page is currently offering to assign
        /// to this slot, or Empty. Written by InputService when a device
        /// connects while this slot's page is open and one of the two
        /// Assignment Prompts settings applies. UI-only state, never
        /// persisted. Cleared on accept, on Not Now, when the device goes
        /// offline, and when it lands on the slot by any other route.</summary>
        public Guid AssignOfferGuid => _assignOfferGuid;

        /// <summary>The banner sentence, built by the writer so the device
        /// name is the same localized name the Devices page shows.</summary>
        public string AssignOfferText
        {
            get => _assignOfferText;
            private set => SetProperty(ref _assignOfferText, value ?? string.Empty);
        }

        public bool HasAssignOffer => _assignOfferGuid != Guid.Empty;

        /// <summary>Raised with the device guid when the user clicks Assign.
        /// MainWindow routes it to DeviceService.AssignDeviceToSlot, the same
        /// entry point drag-and-drop uses.</summary>
        public event EventHandler<Guid> AssignOfferAccepted;

        /// <summary>Raised with the device guid when the user clicks Not Now.
        /// InputService records the (device, slot) pair so the same device is
        /// not offered to this slot again this session.</summary>
        public event EventHandler<Guid> AssignOfferDismissed;

        public void SetAssignOffer(Guid instanceGuid, string deviceName)
        {
            if (instanceGuid == Guid.Empty) { ClearAssignOffer(); return; }
            bool had = HasAssignOffer;
            _assignOfferGuid = instanceGuid;
            AssignOfferText = string.Format(Strings.Instance.Pad_AssignOffer_Format, deviceName ?? string.Empty);
            OnPropertyChanged(nameof(AssignOfferGuid));
            if (!had) OnPropertyChanged(nameof(HasAssignOffer));
        }

        public void ClearAssignOffer()
        {
            if (!HasAssignOffer) return;
            _assignOfferGuid = Guid.Empty;
            AssignOfferText = string.Empty;
            OnPropertyChanged(nameof(AssignOfferGuid));
            OnPropertyChanged(nameof(HasAssignOffer));
        }

        private RelayCommand _acceptAssignOfferCommand;
        public RelayCommand AcceptAssignOfferCommand => _acceptAssignOfferCommand ??= new RelayCommand(() =>
        {
            var guid = _assignOfferGuid;
            if (guid == Guid.Empty) return;
            ClearAssignOffer();
            AssignOfferAccepted?.Invoke(this, guid);
        });

        private RelayCommand _dismissAssignOfferCommand;
        public RelayCommand DismissAssignOfferCommand => _dismissAssignOfferCommand ??= new RelayCommand(() =>
        {
            var guid = _assignOfferGuid;
            if (guid == Guid.Empty) return;
            ClearAssignOffer();
            AssignOfferDismissed?.Invoke(this, guid);
        });

        /// <summary>Slot-level cross-device InputChoice list. Mirrors the
        /// per-MappingItem AvailableInputs but exposed at the slot level
        /// so the Gyro group's Aim Engage picker (and any future slot-wide
        /// pickers) can bind without proxy-walking the Mappings list.
        /// Populated by <c>InputService.PopulateAvailableInputs</c>.</summary>
        public ObservableCollection<InputChoice> SlotAvailableInputs { get; } = new();

        /// <summary>The Motion Gyro row's list (#475): only the bundled gyro
        /// sources, the one kind that row reads. Every other row binds
        /// <see cref="SlotAvailableInputs"/>, which leaves them out.</summary>
        public ObservableCollection<InputChoice> SlotMotionGyroInputs { get; } = new();

        /// <summary>The Motion Accelerometer row's list (#475), the bundled
        /// accelerometer sources.</summary>
        public ObservableCollection<InputChoice> SlotMotionAccelInputs { get; } = new();

        /// <summary>The Up and Down pickers' list: the entries of
        /// <see cref="SlotAvailableInputs"/> an Incremental or Ramp source
        /// reads as a key (<c>SourceKindRuntime.ReadsAsKey</c>). They are
        /// the same <see cref="InputChoice"/> instances, so a row's stored
        /// key selects by reference in either list. A stick, a trigger or
        /// another axis is in the full list and not in this one.</summary>
        public ObservableCollection<InputChoice> SlotKeyInputs { get; } = new();

        /// <summary>A button row's list: the entries of
        /// <see cref="SlotAvailableInputs"/> a button read can press, the same
        /// instances, less a touchpad finger's place
        /// (<c>MappingItem.ButtonReadPressesNothing</c>). The rows whose
        /// target reads its sources as a press bind it
        /// (<c>InputService.PickerListForRow</c>). A finger's place saved on
        /// such a row before stays stored, and its picker shows no
        /// selection.</summary>
        public ObservableCollection<InputChoice> SlotButtonInputs { get; } = new();

        private ICollectionView _slotAvailableInputsView;
        /// <summary>Grouped CollectionView over <see cref="SlotAvailableInputs"/>
        /// keyed on <c>DeviceLabel</c> for the picker's GroupStyle header.</summary>
        public ICollectionView SlotAvailableInputsView
        {
            get
            {
                if (_slotAvailableInputsView == null)
                {
                    _slotAvailableInputsView = CollectionViewSource.GetDefaultView(SlotAvailableInputs);
                    if (_slotAvailableInputsView.GroupDescriptions != null
                        && _slotAvailableInputsView.GroupDescriptions.Count == 0)
                    {
                        _slotAvailableInputsView.GroupDescriptions.Add(
                            new PropertyGroupDescription(nameof(InputChoice.DeviceLabel)));
                    }
                }
                return _slotAvailableInputsView;
            }
        }

        // ─── Mapping picker filter (#322, discussion #302) ───
        //
        // One search box and one device-visibility set, applied as the
        // FILTER of the shared default view every picker on the slot
        // binds. A view filter changes what a dropdown OFFERS, never
        // what a row's binding holds, so saved selections are untouched.

        /// <summary>The key a choice filters under: its device guid, or
        /// "any" for the device-agnostic group (empty guid).</summary>
        internal static string PickerFilterKey(InputChoice c)
            => string.IsNullOrEmpty(c?.DeviceGuid) ? "any" : c.DeviceGuid;

        /// <summary>The filter predicate, pure and test-locked: a choice
        /// shows unless its device is hidden or the search text misses
        /// its display name (case-insensitive substring).</summary>
        internal static bool MatchesPickerFilter(
            InputChoice c, string search, System.Collections.Generic.ISet<string> hiddenKeys)
        {
            if (c == null) return false;
            if (hiddenKeys != null && hiddenKeys.Contains(PickerFilterKey(c))) return false;
            if (!string.IsNullOrEmpty(search)
                && (c.DisplayName == null
                    || c.DisplayName.IndexOf(search, System.StringComparison.OrdinalIgnoreCase) < 0))
                return false;
            return true;
        }

        private string _mappingInputSearch = "";
        /// <summary>Find-as-you-type over the picker list. Session state
        /// by design, never persisted.</summary>
        public string MappingInputSearch
        {
            get => _mappingInputSearch;
            set
            {
                if (SetProperty(ref _mappingInputSearch, value ?? ""))
                    ApplyMappingPickerFilter();
            }
        }

        /// <summary>Hidden picker device keys (guids, plus "any" for the
        /// device-agnostic group). Persisted per slot in the settings
        /// root, not in profiles.</summary>
        internal readonly System.Collections.Generic.HashSet<string> HiddenPickerDeviceKeys
            = new(System.StringComparer.OrdinalIgnoreCase);

        /// <summary>The device-filter popup's rows: one per device group
        /// currently in the picker.</summary>
        public ObservableCollection<PickerDeviceFilterEntry> PickerDeviceFilterEntries { get; } = new();

        /// <summary>True while any filter narrows the list, so the funnel
        /// button can read as engaged.</summary>
        public bool MappingPickerFilterActive
            => HiddenPickerDeviceKeys.Count > 0
               || _mappingInputSearch.Length > 0
               || _mappingSurfaceScope != "All";

        private string _mappingSurfaceScope = "All";
        /// <summary>Keyboard + Mouse table scope: "All", "Keyboard" or
        /// "Mouse" (#408, @Xaklse on Discord). A VIEW control, session-only
        /// like the search text, and distinct from KbmConfig.Surfaces, which
        /// is persistent output configuration. The scope narrows what you are
        /// looking at inside whatever the mode already allows.</summary>
        public string MappingSurfaceScope
        {
            get => _mappingSurfaceScope;
            set
            {
                // Refused rather than coerced, for the reason KbmSurfaces
                // gives: an empty write is a Selector resolving before its
                // items, not a user pick, and coercing it to All would clear a
                // scope the user set.
                if (string.IsNullOrEmpty(value)) return;
                string v = value;
                if (v != "Keyboard" && v != "Mouse") v = "All";
                if (!SetProperty(ref _mappingSurfaceScope, v)) return;
                ApplyMappingPickerFilter();
            }
        }

        /// <summary>Whether a Keyboard + Mouse row survives the slot's
        /// surface mode and the table's scope. Non-KBM rows are unaffected,
        /// so this is a no-op on every other slot type.</summary>
        internal static bool RowMatchesSurface(MappingItem m, string scope, KbmSlotConfig cfg)
        {
            if (m == null) return false;
            var kind = KbmSurfaceOf(m.TargetSettingName);
            if (kind == null) return true;

            // The persistent mode first: a half the slot does not drive has
            // no business showing rows the engine will not dispatch.
            if (cfg != null && !cfg.Allows(kind.Value)) return false;

            // Then the half's device: a key, button or wheel the slot's
            // keyboard or mouse model cannot send is a row that can never
            // fire, so it hides the same way and keeps its binding.
            if (cfg != null && !cfg.DeviceCanSend(m.TargetSettingName)) return false;

            // Then the transient view scope.
            if (scope == "Keyboard") return kind.Value == KbmSurfaceKind.Keyboard;
            if (scope == "Mouse") return kind.Value == KbmSurfaceKind.Mouse;
            return true;
        }

        /// <summary>The rows the slot has, whatever its table shows now: each
        /// row its Keyboard + Mouse surface mode keeps, under no pick, search
        /// or scope of the table's. Search offers a row's options from these
        /// (#574), since the table under the picture holds only the picked
        /// control's rows and the list's box and scope are a view.</summary>
        internal System.Collections.Generic.IEnumerable<MappingItem> RowsOfSlot
        {
            get
            {
                var kbmCfg = OutputType == VirtualControllerType.KeyboardMouse ? KbmConfig : null;
                return Mappings.Where(m => RowMatchesSurface(m, "All", kbmCfg));
            }
        }

        /// <summary>A grid row matches the search when its target label
        /// or its selected source's display name carries the text. Rows
        /// are OUTPUTS, so the device-visibility set does not hide them;
        /// only typed text does.</summary>
        internal static bool RowMatchesSearch(MappingItem m, string search)
        {
            if (m == null) return false;
            if (string.IsNullOrEmpty(search)) return true;
            if (m.TargetLabel != null
                && m.TargetLabel.IndexOf(search, System.StringComparison.OrdinalIgnoreCase) >= 0)
                return true;
            var sel = m.SelectedInput;
            return sel?.DisplayName != null
                && sel.DisplayName.IndexOf(search, System.StringComparison.OrdinalIgnoreCase) >= 0;
        }

        internal void ApplyMappingPickerFilter()
        {
            // Under the picture the search box is not on the page, so text
            // typed into it in the list narrows neither what the bar's
            // pickers offer nor which rows the bar holds (#574).
            bool pictureBar = IsButtonsPictureView;
            string activeSearch = pictureBar ? string.Empty : _mappingInputSearch;

            // The dropdown side: what every picker OFFERS. The Motion rows'
            // two lists (#475), the Up and Down pickers' list and the button
            // rows' list take the same filter as the shared one.
            int shown = -1;
            foreach (var list in new[] { SlotAvailableInputs, SlotMotionGyroInputs, SlotMotionAccelInputs, SlotKeyInputs, SlotButtonInputs })
            {
                var view = ReferenceEquals(list, SlotAvailableInputs)
                    ? SlotAvailableInputsView : CollectionViewSource.GetDefaultView(list);
                if (view == null) continue;
                if (HiddenPickerDeviceKeys.Count == 0 && string.IsNullOrEmpty(activeSearch))
                    view.Filter = null;    // the zero-cost steady state
                else
                {
                    string search = activeSearch;
                    var hidden = HiddenPickerDeviceKeys;
                    view.Filter = o => MatchesPickerFilter(o as InputChoice, search, hidden);
                }
            }

            // The visible side: the TABLE ROWS live-filter as the user
            // types, which is what a search box over a table means.
            bool droppedPick = false;
            var rowView = CollectionViewSource.GetDefaultView(Mappings);
            if (rowView != null)
            {
                // The surface mode narrows rows even with no search and no
                // scope, so the zero-cost null filter only applies when all
                // three are inert (#408).
                var kbmCfg = OutputType == VirtualControllerType.KeyboardMouse ? KbmConfig : null;
                bool surfaceNarrows = _mappingSurfaceScope != "All"
                    || (kbmCfg != null && (kbmCfg.Surfaces != KbmSlotConfig.DefaultSurfaces || kbmCfg.UsesDevices));

                if (pictureBar)
                {
                    // Nothing is picked until the user picks: a control
                    // ringed as the page opened read as a choice nobody had
                    // made (ruled 2026-11-12). A pick that names no row is
                    // no pick either, and is forgotten here: after a change
                    // of the slot's type, and whenever the rows are built
                    // again without it. No row is picked in its place. The
                    // change is told once the rows follow it, as a pick's is.
                    if (_pickedTarget != null && RowOfTarget(_pickedTarget) == null)
                    {
                        _pickedTarget = null;
                        droppedPick = true;
                    }

                    // The bar under the picture holds the picked control's
                    // rows and no others. The slot's surface mode still
                    // applies. The list's scope does not: its box is not on
                    // the page there.
                    var picked = RowOfTarget(_pickedTarget);
                    string pickedTarget = picked?.TargetSettingName;
                    MappingCategory? family = FamilyOf(picked);
                    string control = picked?.Control;
                    rowView.Filter = o => RowMatchesPick(o as MappingItem, pickedTarget, family, control)
                                       && RowMatchesSurface(o as MappingItem, "All", kbmCfg);
                }
                else if (string.IsNullOrEmpty(_mappingInputSearch) && !surfaceNarrows)
                    rowView.Filter = null;
                else
                {
                    string search = _mappingInputSearch;
                    string scope = _mappingSurfaceScope;
                    rowView.Filter = o => RowMatchesSearch(o as MappingItem, search)
                                       && RowMatchesSurface(o as MappingItem, scope, kbmCfg);
                }
                SyncListGroups(rowView);
                // The bar's own rows follow the same changes: rows built
                // again, and what the slot drives.
                RefreshPickedRows();
                shown = 0;
                foreach (var _ in rowView) shown++;
            }

            // Field-provable delivery (the first attempt shipped with no
            // way to tell whether typing reached the filter at all). The
            // length of the search and not its words: the line goes into a
            // problem recording, which can be told to hold nothing typed.
            PadForge.Engine.SdlDiagLog.WriteLine(
                $"MAPFILTER slot={PadIndex} searchLength={_mappingInputSearch?.Length ?? 0} scope={_mappingSurfaceScope} surfaces={(OutputType == VirtualControllerType.KeyboardMouse ? KbmConfig?.Surfaces ?? "n/a" : "n/a")} hiddenDevices={HiddenPickerDeviceKeys.Count} rowsShown={(shown < 0 ? "n/a" : shown.ToString())}/{Mappings.Count}");

            OnPropertyChanged(nameof(MappingPickerFilterActive));
            // The rows may be new objects (a rebuild ends here), so the
            // picked row is read again.
            if (droppedPick) OnPropertyChanged(nameof(PickedTarget));
            RaisePickedChanged();
        }

        /// <summary>Rebuilds the device-filter popup rows from the current
        /// device groups of the slot's three picker lists (the Motion rows
        /// keep their own two, #475). Called after every picker
        /// repopulation, preserving each group's shown/hidden state.</summary>
        public void RebuildPickerDeviceFilterEntries()
        {
            var seen = new System.Collections.Generic.HashSet<string>(System.StringComparer.OrdinalIgnoreCase);
            PickerDeviceFilterEntries.Clear();
            foreach (var list in new[] { SlotAvailableInputs, SlotMotionGyroInputs, SlotMotionAccelInputs })
            {
                foreach (var c in list)
                {
                    string key = PickerFilterKey(c);
                    if (!seen.Add(key)) continue;
                    PickerDeviceFilterEntries.Add(new PickerDeviceFilterEntry(this)
                    {
                        Key = key,
                        Label = c.DeviceLabel,
                        IsShownInternal = !HiddenPickerDeviceKeys.Contains(key),
                    });
                }
            }
            ApplyMappingPickerFilter();
        }

        /// <summary>Restores the persisted hidden set (settings load).</summary>
        public void SetHiddenPickerDeviceKeys(System.Collections.Generic.IEnumerable<string> keys)
        {
            HiddenPickerDeviceKeys.Clear();
            if (keys != null)
                foreach (var k in keys)
                    if (!string.IsNullOrWhiteSpace(k)) HiddenPickerDeviceKeys.Add(k.Trim());
            foreach (var e in PickerDeviceFilterEntries)
                e.IsShownInternal = !HiddenPickerDeviceKeys.Contains(e.Key);
            ApplyMappingPickerFilter();
        }

        /// <summary>The persisted form: the hidden keys, semicolon-joined.</summary>
        public string GetHiddenPickerDeviceKeysJoined()
            => string.Join(";", HiddenPickerDeviceKeys);

        /// <summary>Raised when the hidden set changes so the settings
        /// service can mark dirty and persist.</summary>
        public event System.EventHandler PickerDeviceFilterChanged;

        internal void OnPickerEntryToggled(PickerDeviceFilterEntry e)
        {
            if (e.IsShown) HiddenPickerDeviceKeys.Remove(e.Key);
            else HiddenPickerDeviceKeys.Add(e.Key);
            ApplyMappingPickerFilter();
            PickerDeviceFilterChanged?.Invoke(this, System.EventArgs.Empty);
        }

        /// <summary>One row of the device-filter popup.</summary>
        public sealed class PickerDeviceFilterEntry : ObservableObject
        {
            private readonly PadViewModel _owner;
            public PickerDeviceFilterEntry(PadViewModel owner) { _owner = owner; }
            public string Key { get; set; }
            public string Label { get; set; }
            private bool _isShown = true;
            public bool IsShown
            {
                get => _isShown;
                set { if (SetProperty(ref _isShown, value)) _owner.OnPickerEntryToggled(this); }
            }
            /// <summary>State write that must NOT re-toggle (rebuild and
            /// restore paths).</summary>
            internal bool IsShownInternal
            {
                get => _isShown;
                set { _isShown = value; OnPropertyChanged(nameof(IsShown)); }
            }
        }

        /// <summary>Slot-level InputChoice list for the macro trigger
        /// dropdown (#177): the subset of <see cref="SlotAvailableInputs"/>
        /// that converts to a <c>MacroItem.TriggerInputEntry</c> (raw
        /// buttons, POV directions, axes and sliders, touchpad click,
        /// and touchpad gestures). Populated beside SlotAvailableInputs
        /// by <c>InputService.PopulateAvailableInputs</c>, so the same
        /// Touchpad group enable gates that govern the mapping picker
        /// govern what macros can trigger on.</summary>
        public ObservableCollection<InputChoice> SlotMacroTriggerChoices { get; } = new();

        private ICollectionView _slotMacroTriggerChoicesView;
        /// <summary>Grouped CollectionView over
        /// <see cref="SlotMacroTriggerChoices"/> keyed on
        /// <c>DeviceLabel</c>, matching the other slot-level pickers.</summary>
        public ICollectionView SlotMacroTriggerChoicesView
        {
            get
            {
                if (_slotMacroTriggerChoicesView == null)
                {
                    _slotMacroTriggerChoicesView = CollectionViewSource.GetDefaultView(SlotMacroTriggerChoices);
                    if (_slotMacroTriggerChoicesView.GroupDescriptions != null
                        && _slotMacroTriggerChoicesView.GroupDescriptions.Count == 0)
                    {
                        _slotMacroTriggerChoicesView.GroupDescriptions.Add(
                            new PropertyGroupDescription(nameof(InputChoice.DeviceLabel)));
                    }
                }
                return _slotMacroTriggerChoicesView;
            }
        }

        private MappedDeviceInfo _selectedMappedDevice;

        /// <summary>
        /// The currently selected device within this slot for configuration.
        /// When changed, the mapping grid and deadzone settings should update
        /// to reflect THIS device's PadSetting.
        /// </summary>
        public MappedDeviceInfo SelectedMappedDevice
        {
            get => _selectedMappedDevice;
            set
            {
                var old = _selectedMappedDevice;
                if (SetProperty(ref _selectedMappedDevice, value))
                {
                    if (old != null) old.PropertyChanged -= OnSelectedDevicePropertyChanged;
                    if (value != null) value.PropertyChanged += OnSelectedDevicePropertyChanged;
                    OnPropertyChanged(nameof(HasSelectedDevice));
                    OnPropertyChanged(nameof(SelectedDeviceHasSpeaker));
                    OnPropertyChanged(nameof(SelectedDeviceHasDspChain));
                    OnPropertyChanged(nameof(SelectedDeviceHasHeadphoneJack));
                    OnPropertyChanged(nameof(SelectedDeviceHasHeadsetAndSpeakerPath));
                    OnPropertyChanged(nameof(SelectedDeviceIsDualSenseFamily));
                    OnPropertyChanged(nameof(SelectedDeviceHasDs5AudioBuffer));
                    OnPropertyChanged(nameof(SelectedDeviceHasNoSpeaker));
                    OnPropertyChanged(nameof(SelectedDeviceHasOutputPath));
                    OnPropertyChanged(nameof(SelectedDeviceHasHapticTones));
                    OnPropertyChanged(nameof(SelectedDeviceHasSampledGrips));
                    OnPropertyChanged(nameof(SelectedDevicePlaysHaptics));
                    OnPropertyChanged(nameof(SelectedDeviceHasToneFilter));
                    OnPropertyChanged(nameof(SelectedDeviceHasTouchpadPulse));
                    // The EQ bands are per device and live on DeviceConfig as
                    // one encoded attribute, so the grid rows are rebuilt on
                    // every device switch (#347). Without this the grid would
                    // keep showing the previous pad's EQ and, worse, the next
                    // row edit would write it onto this one.
                    RefreshEqBands();
                    // Pointer group tunables (IrSensorBarPos etc.) are per
                    // (device, slot) on PadSetting; the device-switch reload
                    // repopulates them through the same PadSetting load path
                    // as the gyro tunables.
                    // The mirror source is per device; re-point the combo at
                    // the newly selected device's value.
                    // Ordered after the config swap below now, and shared with
                    // the in-place identity nudge. Refreshing it here read the
                    // OUTGOING device's endpoint and nothing raised the property
                    // again after the bind, so the combo kept the old value.
                    if (IsTabShown(AudioTabIndex)) RefreshMirrorSources();
                    else OnPropertyChanged(nameof(SelectedMirrorSourceId));
                    // Swap the Lighting group's bound config to the new
                    // device's per-device entry. UI bindings that resolve
                    // DeviceConfig.* re-evaluate against the new
                    // reference.
                    BindDeviceConfigForDevice(value?.InstanceGuid ?? Guid.Empty);
                    // The engage picker projection reads the NEW device's
                    // config, so re-resolve after the config swap (#185).
                    OnPropertyChanged(nameof(MirrorEngageSelectedInput));
                    RaiseMagCalibration();
                    SelectedDeviceChanged?.Invoke(this, value);
                }
            }
        }

        /// <summary>Whether a device is selected for configuration.</summary>
        public bool HasSelectedDevice => _selectedMappedDevice != null;

        private void OnSelectedDevicePropertyChanged(object sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(MappedDeviceInfo.IsOnline))
                _mapAllCommand?.NotifyCanExecuteChanged();
        }

        /// <summary>
        /// Raised when the user selects a different device within this slot.
        /// InputService should reload the PadSetting for the newly selected device.
        /// </summary>
        public event EventHandler<MappedDeviceInfo> SelectedDeviceChanged;

        /// <summary>
        /// Forces the same notification chain the setter would fire when
        /// <see cref="SelectedMappedDevice"/>'s underlying device changes
        /// without the object reference itself changing. InputService's
        /// SyncMappedDevices mutates existing MappedDeviceInfo entries in
        /// place to minimize ObservableCollection churn, so unassigning a
        /// device that sat above the previously-selected one (e.g. removing
        /// "All Keyboards (Merged)" from a slot that also has a DualSense)
        /// rewrites the selected entry's Name + InstanceGuid + IsOnline
        /// while keeping the same object — without this nudge, listeners
        /// that gate on PropertyChanged (PadPage.SyncTabVisibility, the
        /// FFB / Lighting / Adaptive Triggers groups, the HM dispatcher
        /// re-attachment) miss the device identity swap and stay pinned
        /// to the prior device's capabilities.
        /// </summary>
        public void NotifySelectedMappedDeviceIdentityChanged()
        {
            // Everything the selected device projects, not just one flag. An
            // unassign that rewrites the selected entry IN PLACE left every
            // capability gate and the equalizer grid reading the previous
            // device, because only the setter raised them.
            BindDeviceConfigForDevice(_selectedMappedDevice?.InstanceGuid ?? Guid.Empty);
            OnPropertyChanged(nameof(HasSelectedDevice));
            OnPropertyChanged(nameof(SelectedDeviceHasSpeaker));
            OnPropertyChanged(nameof(SelectedDeviceHasDspChain));
            OnPropertyChanged(nameof(SelectedDeviceHasHeadphoneJack));
            OnPropertyChanged(nameof(SelectedDeviceHasHeadsetAndSpeakerPath));
            OnPropertyChanged(nameof(SelectedDeviceIsDualSenseFamily));
            OnPropertyChanged(nameof(SelectedDeviceHasDs5AudioBuffer));
            OnPropertyChanged(nameof(SelectedDeviceHasNoSpeaker));
            OnPropertyChanged(nameof(SelectedDeviceHasOutputPath));
            OnPropertyChanged(nameof(SelectedDeviceHasHapticTones));
            OnPropertyChanged(nameof(SelectedDeviceHasSampledGrips));
            OnPropertyChanged(nameof(SelectedDevicePlaysHaptics));
            OnPropertyChanged(nameof(SelectedDeviceHasToneFilter));
            OnPropertyChanged(nameof(SelectedDeviceHasTouchpadPulse));
            RefreshEqBands();
            if (IsTabShown(AudioTabIndex)) RefreshMirrorSources();
            else OnPropertyChanged(nameof(SelectedMirrorSourceId));
            OnPropertyChanged(nameof(MirrorEngageSelectedInput));
            RaiseMagCalibration();
            OnPropertyChanged(nameof(SelectedMappedDevice));
            SelectedDeviceChanged?.Invoke(this, _selectedMappedDevice);
        }

        private string _mappedDeviceName = Strings.Instance.Mapping_NoDeviceMapped;

        public string MappedDeviceName
        {
            get => _mappedDeviceName;
            set => SetProperty(ref _mappedDeviceName, value);
        }

        private Guid _mappedDeviceGuid;

        public Guid MappedDeviceGuid
        {
            get => _mappedDeviceGuid;
            set => SetProperty(ref _mappedDeviceGuid, value);
        }

        private bool _isDeviceOnline;

        public bool IsDeviceOnline
        {
            get => _isDeviceOnline;
            set => SetProperty(ref _isDeviceOnline, value);
        }

        // ═══════════════════════════════════════════════
        //  XInput output state (for visualizer) — unchanged
        // ═══════════════════════════════════════════════

        private bool _buttonA;
        public bool ButtonA { get => _buttonA; set => SetProperty(ref _buttonA, value); }

        private bool _buttonB;
        public bool ButtonB { get => _buttonB; set => SetProperty(ref _buttonB, value); }

        private bool _buttonX;
        public bool ButtonX { get => _buttonX; set => SetProperty(ref _buttonX, value); }

        private bool _buttonY;
        public bool ButtonY { get => _buttonY; set => SetProperty(ref _buttonY, value); }

        private bool _leftShoulder;
        public bool LeftShoulder { get => _leftShoulder; set => SetProperty(ref _leftShoulder, value); }

        private bool _rightShoulder;
        public bool RightShoulder { get => _rightShoulder; set => SetProperty(ref _rightShoulder, value); }

        private bool _buttonBack;
        public bool ButtonBack { get => _buttonBack; set => SetProperty(ref _buttonBack, value); }

        private bool _buttonStart;
        public bool ButtonStart { get => _buttonStart; set => SetProperty(ref _buttonStart, value); }

        private bool _leftThumbButton;
        public bool LeftThumbButton { get => _leftThumbButton; set => SetProperty(ref _leftThumbButton, value); }

        private bool _rightThumbButton;
        public bool RightThumbButton { get => _rightThumbButton; set => SetProperty(ref _rightThumbButton, value); }

        private bool _buttonGuide;
        public bool ButtonGuide { get => _buttonGuide; set => SetProperty(ref _buttonGuide, value); }

        private bool _buttonShare;
        /// <summary>Share button live state. <see cref="UpdateFromEngineState"/>
        /// mirrors <see cref="Gamepad.Share"/> into it, and on a raw-surface
        /// slot UpdateNintendoPreviewFromRaw writes it from the wire table.
        /// Drives the 2D overlay and 3D mesh accent on press.</summary>
        public bool ButtonShare { get => _buttonShare; set => SetProperty(ref _buttonShare, value); }

        private bool _buttonMute;
        /// <summary>DualSense mic mute button live state.</summary>
        public bool ButtonMute { get => _buttonMute; set => SetProperty(ref _buttonMute, value); }

        // LeftPaddle / RightPaddle are declared below with the Switch 2 Pro
        // raw-bridge properties. UpdateFromEngineState also writes them from
        // Gamepad.LeftPaddle / RightPaddle on every slot whose preview does
        // not ride the raw surface, so both surfaces share the pair.

        private bool _leftFunction;
        public bool LeftFunction { get => _leftFunction; set => SetProperty(ref _leftFunction, value); }

        private bool _rightFunction;
        public bool RightFunction { get => _rightFunction; set => SetProperty(ref _rightFunction, value); }

        private bool _buttonC;
        /// <summary>Switch 2 Pro C Button live state. Written by the raw
        /// bridge (wire index 20); drives 2D overlay + 3D mesh accent.</summary>
        public bool ButtonC { get => _buttonC; set => SetProperty(ref _buttonC, value); }

        private bool _leftPaddle;
        /// <summary>Switch 2 Pro GL, wire index 19.</summary>
        public bool LeftPaddle { get => _leftPaddle; set => SetProperty(ref _leftPaddle, value); }

        private bool _rightPaddle;
        /// <summary>Switch 2 Pro GR, wire index 18.</summary>
        public bool RightPaddle { get => _rightPaddle; set => SetProperty(ref _rightPaddle, value); }

        // Valve controls, written by the raw bridge from the family's wire
        // table; they drive the 2D overlays and 3D mesh accents. Paddle
        // handedness is the translator's: Paddle1 = R4, Paddle2 = L4,
        // Paddle3 = R5, Paddle4 = L5. LeftGrip / RightGrip are the 2015
        // pad's rear grips.
        private bool _buttonQuickAccess;
        public bool ButtonQuickAccess { get => _buttonQuickAccess; set => SetProperty(ref _buttonQuickAccess, value); }
        private bool _paddle1, _paddle2, _paddle3, _paddle4;
        public bool Paddle1 { get => _paddle1; set => SetProperty(ref _paddle1, value); }
        public bool Paddle2 { get => _paddle2; set => SetProperty(ref _paddle2, value); }
        public bool Paddle3 { get => _paddle3; set => SetProperty(ref _paddle3, value); }
        public bool Paddle4 { get => _paddle4; set => SetProperty(ref _paddle4, value); }
        private bool _leftGrip, _rightGrip;
        public bool LeftGrip { get => _leftGrip; set => SetProperty(ref _leftGrip, value); }
        public bool RightGrip { get => _rightGrip; set => SetProperty(ref _rightGrip, value); }
        private bool _leftTouchpadClick, _rightTouchpadClick;
        public bool LeftTouchpadClick { get => _leftTouchpadClick; set => SetProperty(ref _leftTouchpadClick, value); }
        public bool RightTouchpadClick { get => _rightTouchpadClick; set => SetProperty(ref _rightTouchpadClick, value); }
        // The capacitive sensors HIDMaestro 1.12.0 names on the Deck and the
        // 2026 pad: the stick tops on both, the grips on the 2026 pad. The
        // previews draw a stick touch as a faint wash over the stick's cap.
        private bool _leftStickTouch, _rightStickTouch, _leftGripTouch, _rightGripTouch;
        public bool LeftStickTouch { get => _leftStickTouch; set => SetProperty(ref _leftStickTouch, value); }
        public bool RightStickTouch { get => _rightStickTouch; set => SetProperty(ref _rightStickTouch, value); }
        public bool LeftGripTouch { get => _leftGripTouch; set => SetProperty(ref _leftGripTouch, value); }
        public bool RightGripTouch { get => _rightGripTouch; set => SetProperty(ref _rightGripTouch, value); }

        private bool _dpadUp;
        public bool DPadUp { get => _dpadUp; set => SetProperty(ref _dpadUp, value); }

        private bool _dpadDown;
        public bool DPadDown { get => _dpadDown; set => SetProperty(ref _dpadDown, value); }

        private bool _dpadLeft;
        public bool DPadLeft { get => _dpadLeft; set => SetProperty(ref _dpadLeft, value); }

        private bool _dpadRight;
        public bool DPadRight { get => _dpadRight; set => SetProperty(ref _dpadRight, value); }

        private double _leftTrigger;
        public double LeftTrigger { get => _leftTrigger; set => SetProperty(ref _leftTrigger, value); }

        private double _rightTrigger;
        public double RightTrigger { get => _rightTrigger; set => SetProperty(ref _rightTrigger, value); }

        private double _thumbLX = 0.5;
        public double ThumbLX { get => _thumbLX; set => SetProperty(ref _thumbLX, value); }

        private double _thumbLY = 0.5;
        public double ThumbLY { get => _thumbLY; set => SetProperty(ref _thumbLY, value); }

        private double _thumbRX = 0.5;
        public double ThumbRX { get => _thumbRX; set => SetProperty(ref _thumbRX, value); }

        private double _thumbRY = 0.5;
        public double ThumbRY { get => _thumbRY; set => SetProperty(ref _thumbRY, value); }

        private short _rawThumbLX;
        public short RawThumbLX { get => _rawThumbLX; set => SetProperty(ref _rawThumbLX, value); }

        private short _rawThumbLY;
        public short RawThumbLY { get => _rawThumbLY; set => SetProperty(ref _rawThumbLY, value); }

        private short _rawThumbRX;
        public short RawThumbRX { get => _rawThumbRX; set => SetProperty(ref _rawThumbRX, value); }

        private short _rawThumbRY;
        public short RawThumbRY { get => _rawThumbRY; set => SetProperty(ref _rawThumbRY, value); }

        private ushort _rawLeftTrigger;
        public ushort RawLeftTrigger { get => _rawLeftTrigger; set => SetProperty(ref _rawLeftTrigger, value); }

        private ushort _rawRightTrigger;
        public ushort RawRightTrigger { get => _rawRightTrigger; set => SetProperty(ref _rawRightTrigger, value); }

        // ── Touchpad live state (PlayStation slot only — surfaced for the
        //    2D / 3D / web preview to render finger dots + click highlight) ──
        private float _touchpadFinger0X, _touchpadFinger0Y;
        private bool _touchpadFinger0Down;
        private float _touchpadFinger1X, _touchpadFinger1Y;
        private bool _touchpadFinger1Down;
        private bool _touchpadClickPressed;

        /// <summary>Finger 0 X (0..1, normalized to touchpad width).</summary>
        public float TouchpadFinger0X { get => _touchpadFinger0X; set => SetProperty(ref _touchpadFinger0X, value); }

        /// <summary>Finger 0 Y (0..1, normalized to touchpad height).</summary>
        public float TouchpadFinger0Y { get => _touchpadFinger0Y; set => SetProperty(ref _touchpadFinger0Y, value); }

        /// <summary>Finger 0 contact state.</summary>
        public bool TouchpadFinger0Down { get => _touchpadFinger0Down; set => SetProperty(ref _touchpadFinger0Down, value); }

        public float TouchpadFinger1X { get => _touchpadFinger1X; set => SetProperty(ref _touchpadFinger1X, value); }
        public float TouchpadFinger1Y { get => _touchpadFinger1Y; set => SetProperty(ref _touchpadFinger1Y, value); }
        public bool TouchpadFinger1Down { get => _touchpadFinger1Down; set => SetProperty(ref _touchpadFinger1Down, value); }

        /// <summary>True while the touchpad-click button is held (full-surface
        /// blue highlight in the previews).</summary>
        public bool TouchpadClickPressed { get => _touchpadClickPressed; set => SetProperty(ref _touchpadClickPressed, value); }

        // ── The touchpad of the device picked under Driven by, for the
        //    Touchpad card's live view (the sections pass of #574). The slot's
        //    state above is the virtual controller's own touchpad, which an
        //    Xbox slot never has, so the card reads the device's. Positions
        //    run from 0 to 1 across and down the pad the card's Touchpad
        //    Number picks (ShowDeviceTouchpad). ──
        private float _deviceTouchX0, _deviceTouchY0, _deviceTouchX1, _deviceTouchY1;
        private bool _deviceTouchDown0, _deviceTouchDown1;

        public float DeviceTouchX0 { get => _deviceTouchX0; set => SetProperty(ref _deviceTouchX0, value); }
        public float DeviceTouchY0 { get => _deviceTouchY0; set => SetProperty(ref _deviceTouchY0, value); }
        public bool DeviceTouchDown0 { get => _deviceTouchDown0; set => SetProperty(ref _deviceTouchDown0, value); }
        public float DeviceTouchX1 { get => _deviceTouchX1; set => SetProperty(ref _deviceTouchX1, value); }
        public float DeviceTouchY1 { get => _deviceTouchY1; set => SetProperty(ref _deviceTouchY1, value); }
        public bool DeviceTouchDown1 { get => _deviceTouchDown1; set => SetProperty(ref _deviceTouchDown1, value); }

        private bool _deviceTouchTapered;

        /// <summary>Whether the device's pad is a PlayStation pad, whose
        /// sides close in toward its foot, so the live view draws that
        /// outline. Any other pad is drawn as a rounded rectangle.</summary>
        public bool DeviceTouchTapered { get => _deviceTouchTapered; set => SetProperty(ref _deviceTouchTapered, value); }

        private Guid _deviceTouchDevice;
        private int _deviceTouchPad = -1;

        /// <summary>Draws one touchpad of the device picked under Driven by
        /// on the Touchpad card's live view: the pad the card's Touchpad
        /// Number picks (<see cref="SelectedTouchpadIndex"/>), its first two
        /// fingers. Discussion #596: the view drew the first pad whatever the
        /// pick, so a Steam Controller's second pad never showed. A position
        /// is written before its finger's contact, so a finger that lands is
        /// drawn where it landed, and it stays while the finger is up. A
        /// change of device or pad clears it, since it was another pad's. A
        /// pick past the pads the device reads now draws no finger.</summary>
        /// <param name="device">The device picked under Driven by, or
        /// <see cref="Guid.Empty"/> when none is.</param>
        /// <param name="pads">The device's touchpads as it reads them now, or
        /// null when it has none.</param>
        /// <param name="tapered">Whether the device's pad is a PlayStation
        /// pad (<see cref="DeviceTouchTapered"/>).</param>
        internal void ShowDeviceTouchpad(Guid device, TouchpadInputState[] pads, bool tapered)
        {
            int index = _selectedTouchpadIndex;
            if (device != _deviceTouchDevice || index != _deviceTouchPad)
            {
                _deviceTouchDevice = device;
                _deviceTouchPad = index;
                DeviceTouchX0 = 0f;
                DeviceTouchY0 = 0f;
                DeviceTouchX1 = 0f;
                DeviceTouchY1 = 0f;
            }
            var pad = pads != null && index >= 0 && index < pads.Length ? pads[index] : null;
            bool down0 = pad != null && pad.MaxFingers > 0 && pad.FingerDown[0];
            bool down1 = pad != null && pad.MaxFingers > 1 && pad.FingerDown[1];
            if (down0) { DeviceTouchX0 = pad.FingerX[0]; DeviceTouchY0 = pad.FingerY[0]; }
            if (down1) { DeviceTouchX1 = pad.FingerX[1]; DeviceTouchY1 = pad.FingerY[1]; }
            DeviceTouchDown0 = down0;
            DeviceTouchDown1 = down1;
            DeviceTouchTapered = tapered;
        }

        // ── Per-device values for stick/trigger tab previews ──
        // These show the selected device only, not the combined slot.

        private double _deviceThumbLX = 0.5;
        public double DeviceThumbLX { get => _deviceThumbLX; set => SetProperty(ref _deviceThumbLX, value); }

        private double _deviceThumbLY = 0.5;
        public double DeviceThumbLY { get => _deviceThumbLY; set => SetProperty(ref _deviceThumbLY, value); }

        private double _deviceThumbRX = 0.5;
        public double DeviceThumbRX { get => _deviceThumbRX; set => SetProperty(ref _deviceThumbRX, value); }

        private double _deviceThumbRY = 0.5;
        public double DeviceThumbRY { get => _deviceThumbRY; set => SetProperty(ref _deviceThumbRY, value); }

        private short _deviceRawThumbLX;
        public short DeviceRawThumbLX { get => _deviceRawThumbLX; set => SetProperty(ref _deviceRawThumbLX, value); }

        private short _deviceRawThumbLY;
        public short DeviceRawThumbLY { get => _deviceRawThumbLY; set => SetProperty(ref _deviceRawThumbLY, value); }

        private short _deviceRawThumbRX;
        public short DeviceRawThumbRX { get => _deviceRawThumbRX; set => SetProperty(ref _deviceRawThumbRX, value); }

        private short _deviceRawThumbRY;
        public short DeviceRawThumbRY { get => _deviceRawThumbRY; set => SetProperty(ref _deviceRawThumbRY, value); }

        private double _deviceLeftTrigger;
        public double DeviceLeftTrigger { get => _deviceLeftTrigger; set => SetProperty(ref _deviceLeftTrigger, value); }

        private double _deviceRightTrigger;
        public double DeviceRightTrigger { get => _deviceRightTrigger; set => SetProperty(ref _deviceRightTrigger, value); }

        private ushort _deviceRawLeftTrigger;
        public ushort DeviceRawLeftTrigger { get => _deviceRawLeftTrigger; set => SetProperty(ref _deviceRawLeftTrigger, value); }

        private ushort _deviceRawRightTrigger;
        public ushort DeviceRawRightTrigger { get => _deviceRawRightTrigger; set => SetProperty(ref _deviceRawRightTrigger, value); }

        // ═══════════════════════════════════════════════
        //  Mapping rows — unchanged
        // ═══════════════════════════════════════════════

        public ObservableCollection<MappingItem> Mappings { get; } =
            new ObservableCollection<MappingItem>();

        private void OnMappingsChangedForPipelineChips(object sender,
            System.Collections.Specialized.NotifyCollectionChangedEventArgs e)
        {
            // Row set changed, so the pipeline chips' cached owning rows
            // are stale. Flag the config recompute. The 1 s throttle in
            // RefreshPipelineChips covers in-place row edits.
            _pipelineChipsConfigDirty = true;
        }

        // ─────────────────────────────────────────────
        //  Pipeline heat chips (#175 item 10)
        //
        //  Five fixed chips above the Mappings grid, one per transform
        //  pipeline kind (Curve, Gyro, Shift Layers, Inverted, Deadzone). Active =
        //  the pipeline carries configuration; Live = an owning row's
        //  live value is past its gate this frame (rowfire flags set by
        //  InputService.UpdateMappingLiveValues, which also calls
        //  RefreshPipelineChips on the same 30 Hz Pad-page lane, so no
        //  extra timer). All UI-only session state, never persisted.
        // ─────────────────────────────────────────────

        private bool _pipelineCurveActive;
        public bool PipelineCurveActive
        {
            get => _pipelineCurveActive;
            set { if (SetProperty(ref _pipelineCurveActive, value)) OnPropertyChanged(nameof(HasAnyPipelineChips)); }
        }
        private bool _pipelineCurveLive;
        public bool PipelineCurveLive { get => _pipelineCurveLive; set => SetProperty(ref _pipelineCurveLive, value); }
        private System.Collections.Generic.IReadOnlyList<PipelineTipRow> _pipelineCurveTipRows = System.Array.Empty<PipelineTipRow>();
        public System.Collections.Generic.IReadOnlyList<PipelineTipRow> PipelineCurveTipRows { get => _pipelineCurveTipRows; private set => SetProperty(ref _pipelineCurveTipRows, value); }

        private bool _pipelineGyroActive;
        public bool PipelineGyroActive
        {
            get => _pipelineGyroActive;
            set { if (SetProperty(ref _pipelineGyroActive, value)) OnPropertyChanged(nameof(HasAnyPipelineChips)); }
        }
        private bool _pipelineGyroLive;
        public bool PipelineGyroLive { get => _pipelineGyroLive; set => SetProperty(ref _pipelineGyroLive, value); }
        private System.Collections.Generic.IReadOnlyList<PipelineTipRow> _pipelineGyroTipRows = System.Array.Empty<PipelineTipRow>();
        public System.Collections.Generic.IReadOnlyList<PipelineTipRow> PipelineGyroTipRows { get => _pipelineGyroTipRows; private set => SetProperty(ref _pipelineGyroTipRows, value); }

        private bool _pipelineShiftActive;
        public bool PipelineShiftActive
        {
            get => _pipelineShiftActive;
            set { if (SetProperty(ref _pipelineShiftActive, value)) OnPropertyChanged(nameof(HasAnyPipelineChips)); }
        }
        private bool _pipelineShiftLive;
        public bool PipelineShiftLive { get => _pipelineShiftLive; set => SetProperty(ref _pipelineShiftLive, value); }
        private string _pipelineShiftSummary = "";
        public string PipelineShiftSummary { get => _pipelineShiftSummary; set => SetProperty(ref _pipelineShiftSummary, value ?? ""); }

        private bool _pipelineInvertActive;
        public bool PipelineInvertActive
        {
            get => _pipelineInvertActive;
            set { if (SetProperty(ref _pipelineInvertActive, value)) OnPropertyChanged(nameof(HasAnyPipelineChips)); }
        }
        private bool _pipelineInvertLive;
        public bool PipelineInvertLive { get => _pipelineInvertLive; set => SetProperty(ref _pipelineInvertLive, value); }
        private System.Collections.Generic.IReadOnlyList<PipelineTipRow> _pipelineInvertTipRows = System.Array.Empty<PipelineTipRow>();
        public System.Collections.Generic.IReadOnlyList<PipelineTipRow> PipelineInvertTipRows { get => _pipelineInvertTipRows; private set => SetProperty(ref _pipelineInvertTipRows, value); }

        private bool _pipelineDeadZoneActive;
        public bool PipelineDeadZoneActive
        {
            get => _pipelineDeadZoneActive;
            set { if (SetProperty(ref _pipelineDeadZoneActive, value)) OnPropertyChanged(nameof(HasAnyPipelineChips)); }
        }
        private bool _pipelineDeadZoneLive;
        public bool PipelineDeadZoneLive { get => _pipelineDeadZoneLive; set => SetProperty(ref _pipelineDeadZoneLive, value); }
        private System.Collections.Generic.IReadOnlyList<PipelineTipRow> _pipelineDeadZoneTipRows = System.Array.Empty<PipelineTipRow>();
        public System.Collections.Generic.IReadOnlyList<PipelineTipRow> PipelineDeadZoneTipRows { get => _pipelineDeadZoneTipRows; private set => SetProperty(ref _pipelineDeadZoneTipRows, value); }

        /// <summary>Chip-row visibility gate: collapse the whole strip
        /// when no pipeline carries configuration.</summary>
        public bool HasAnyPipelineChips =>
            _pipelineCurveActive || _pipelineGyroActive || _pipelineShiftActive
            || _pipelineInvertActive || _pipelineDeadZoneActive;

        /// <summary>Row owns the Inverted pipeline: a mapped primary with the
        /// invert transform on. Extra-source Invert is excluded on
        /// purpose. On a bipolar pair it encodes the negative direction,
        /// not an inversion transform.</summary>
        public static bool IsInvertPipelineRow(MappingItem m) =>
            m != null && m.IsMapped && m.IsInverted;

        /// <summary>Row owns the Deadzone pipeline: per-mapping deadzone moved
        /// off its 50% default (MappingItem initializer +
        /// ResetDeadZoneCommand) on a row where it applies.</summary>
        public static bool IsDeadZonePipelineRow(MappingItem m) =>
            m != null && m.IsDeadZoneApplicable && m.MappingDeadZone != 50;

        /// <summary>Row owns the Gyro pipeline: primary or any extra
        /// source reads a "Gyro *" axis. Motion-passthrough rows use
        /// "Motion *" descriptors, so the auto-created Sony passthrough
        /// never lights this chip.</summary>
        public static bool IsGyroPipelineRow(MappingItem m)
        {
            if (m == null) return false;
            if (m.IsGyroSource) return true;
            foreach (var s in m.ExtraSources)
            {
                if (s != null && !string.IsNullOrEmpty(s.Descriptor)
                    && s.Descriptor.StartsWith("Gyro ", StringComparison.Ordinal))
                    return true;
            }
            return false;
        }

        /// <summary>Row owns the Curve pipeline: its target is one of the
        /// six curve-bearing outputs and that output's sensitivity curve
        /// is non-linear (defaults "0" / "0,0;1,1" both parse linear via
        /// CurveLut.IsLinear).</summary>
        public bool IsCurvePipelineRow(MappingItem m)
        {
            if (m == null) return false;
            string curve = CurveStringForTarget(m.TargetSettingName);
            return curve != null && !Common.CurveLut.IsLinear(curve);
        }

        private string CurveStringForTarget(string target) => target switch
        {
            "LeftThumbAxisX" => LeftSensitivityCurveX,
            "LeftThumbAxisY" => LeftSensitivityCurveY,
            "RightThumbAxisX" => RightSensitivityCurveX,
            "RightThumbAxisY" => RightSensitivityCurveY,
            "LeftTrigger" => LeftTriggerSensitivityCurve,
            "RightTrigger" => RightTriggerSensitivityCurve,
            _ => CurveStringForRawAxisTarget(target),
        };

        /// <summary>Curve for a RawAxis{n} target, which is what an Extended or
        /// Nintendo slot's rows carry instead of the six named ones above.
        /// Without this the curve pipeline chip never lit on those slots: the
        /// switch fell to null and the row read as having no curve, however
        /// non-linear its stick or trigger actually was.
        ///
        /// <para>Resolved against the axis indices the config items already
        /// STORE (AxisXIndex / AxisYIndex / AxisIndex), which RebuildStickConfigs
        /// fills from the slot's own ComputeAxisLayout. Deliberately not a
        /// hardcoded 0..5 map: the Extended layout interleaves sticks and
        /// triggers by count, so a fixed table would be right only for the
        /// common shape and silently wrong for the rest.</para></summary>
        private string CurveStringForRawAxisTarget(string target)
        {
            if (string.IsNullOrEmpty(target)
                || !target.StartsWith("RawAxis", StringComparison.Ordinal)
                || !int.TryParse(target.AsSpan("RawAxis".Length), out int axis))
                return null;

            foreach (var st in StickConfigs)
            {
                if (st == null) continue;
                if (st.AxisXIndex == axis) return st.SensitivityCurveX;
                if (st.AxisYIndex == axis) return st.SensitivityCurveY;
            }
            foreach (var tr in TriggerConfigs)
            {
                if (tr != null && tr.AxisIndex == axis) return tr.SensitivityCurve;
            }
            return null;
        }

        // Config-derived chip state (Active flags, tooltip listings,
        // owning rows, MatchPreset lookups) only moves on user edits, so it
        // recomputes on a dirty flag (row add/remove) or at most once
        // per second, the same 1 s cadence the dashboard's stage ledger
        // rides. The 30 Hz tick path below only reads rowfire flags.
        private bool _pipelineChipsConfigDirty = true;
        private long _pipelineChipsConfigTick;
        private readonly System.Collections.Generic.List<MappingItem> _pipelineCurveRows = new();
        private readonly System.Collections.Generic.List<MappingItem> _pipelineGyroRows = new();
        private readonly System.Collections.Generic.List<MappingItem> _pipelineInvertRows = new();
        private readonly System.Collections.Generic.List<MappingItem> _pipelineDeadZoneRows = new();
        private string _pipelineShiftIdleSummary = "";

        // MatchPreset memo. Each miss costs seven parse/serialize
        // passes (Normalize per preset), so the config recompute reads
        // the cached name for a seen curve string. Preset names are
        // localized, so OnCultureChanged clears the cache. UI thread only.
        private static readonly System.Collections.Generic.Dictionary<string, string> _matchPresetCache = new();
        private static string MatchPresetCached(string curve)
        {
            curve ??= string.Empty;
            if (!_matchPresetCache.TryGetValue(curve, out var name))
            {
                name = Common.CurveLut.MatchPreset(curve);
                _matchPresetCache[curve] = name;
            }
            return name;
        }

        /// <summary>Refreshes chip liveness from the current Mappings
        /// rows. Called by InputService.UpdateMappingLiveValues right
        /// after the rowfire pass so IsInputActive reflects this tick.
        /// The engaged layer mask comes from the same engine poll the
        /// shift flyout uses (InputManager.GetEngagedLayerMask).
        /// Presence + tooltip listings ride the throttled config
        /// recompute, not this per-tick path.</summary>
        public void RefreshPipelineChips(string engagedLayerMask)
        {
            long tick = Environment.TickCount64;
            if (_pipelineChipsConfigDirty || tick - _pipelineChipsConfigTick >= 1000)
            {
                _pipelineChipsConfigDirty = false;
                _pipelineChipsConfigTick = tick;
                RecomputePipelineChipConfig();
            }

            // Per-tick lane: liveness booleans only, OR-ed over the
            // cached owning rows' rowfire flags.
            bool curveLive = false, gyroLive = false, invertLive = false, dzLive = false;
            foreach (var m in _pipelineCurveRows) curveLive |= m.IsInputActive;
            foreach (var m in _pipelineGyroRows) gyroLive |= m.IsInputActive;
            foreach (var m in _pipelineInvertRows) invertLive |= m.IsInputActive;
            foreach (var m in _pipelineDeadZoneRows) dzLive |= m.IsInputActive;
            PipelineCurveLive = PipelineCurveActive && curveLive;
            PipelineGyroLive = PipelineGyroActive && gyroLive;
            PipelineInvertLive = PipelineInvertActive && invertLive;
            PipelineDeadZoneLive = PipelineDeadZoneActive && dzLive;

            // Shift Layers flames while the engine holds a non-Base layer. The
            // summary swaps between the engaged layer's name and the
            // cached idle layer list.
            bool shiftEngaged = PipelineShiftActive
                && !string.IsNullOrEmpty(engagedLayerMask)
                && !string.Equals(engagedLayerMask, "Base", StringComparison.Ordinal);
            PipelineShiftLive = shiftEngaged;
            if (shiftEngaged)
            {
                string engagedName = engagedLayerMask;
                foreach (var t in LayerTabs)
                {
                    if (t != null && string.Equals(t.LayerMask, engagedLayerMask, StringComparison.Ordinal))
                    { engagedName = t.LayerName; break; }
                }
                PipelineShiftSummary = engagedName;
            }
            else
            {
                PipelineShiftSummary = _pipelineShiftIdleSummary;
            }
        }

        /// <summary>Recomputes the config-derived chip state: which
        /// rows own each pipeline, the Active flags, and the tooltip
        /// row listings (including the MatchPreset names). Runs on the
        /// dirty flag / 1 s throttle inside RefreshPipelineChips, never
        /// per tick.</summary>
        private void RecomputePipelineChipConfig()
        {
            _pipelineCurveRows.Clear();
            _pipelineGyroRows.Clear();
            _pipelineInvertRows.Clear();
            _pipelineDeadZoneRows.Clear();

            foreach (var m in Mappings)
            {
                if (m == null) continue;
                if (IsCurvePipelineRow(m)) _pipelineCurveRows.Add(m);
                if (IsGyroPipelineRow(m)) _pipelineGyroRows.Add(m);
                if (IsInvertPipelineRow(m)) _pipelineInvertRows.Add(m);
                if (IsDeadZonePipelineRow(m)) _pipelineDeadZoneRows.Add(m);
            }

            PipelineCurveActive = _pipelineCurveRows.Count > 0;
            PipelineGyroActive = _pipelineGyroRows.Count > 0;
            PipelineInvertActive = _pipelineInvertRows.Count > 0;
            PipelineDeadZoneActive = _pipelineDeadZoneRows.Count > 0;

            // Structured tooltip listings (user report 2026-07-05: the
            // old single-string summary ran the whole controller's rows
            // on one long line, with no device attribution). Swap only
            // on content change: this recompute runs every second, and
            // replacing an equal list would re-render an open tooltip.
            var curveTip = BuildPipelineTipRows(_pipelineCurveRows,
                m => MatchPresetCached(CurveStringForTarget(m.TargetSettingName)));
            if (!TipRowsEqual(_pipelineCurveTipRows, curveTip)) PipelineCurveTipRows = curveTip;
            var gyroTip = BuildPipelineTipRows(_pipelineGyroRows, null);
            if (!TipRowsEqual(_pipelineGyroTipRows, gyroTip)) PipelineGyroTipRows = gyroTip;
            var invertTip = BuildPipelineTipRows(_pipelineInvertRows, null);
            if (!TipRowsEqual(_pipelineInvertTipRows, invertTip)) PipelineInvertTipRows = invertTip;
            var dzTip = BuildPipelineTipRows(_pipelineDeadZoneRows, m => m.MappingDeadZone + "%");
            if (!TipRowsEqual(_pipelineDeadZoneTipRows, dzTip)) PipelineDeadZoneTipRows = dzTip;

            // Shift Layers: present when the slot has any layer beyond Base.
            bool shiftActive = LayerTabs.Count > 1;
            PipelineShiftActive = shiftActive;
            if (shiftActive)
            {
                var names = new System.Collections.Generic.List<string>();
                foreach (var t in LayerTabs)
                    if (t != null && !t.IsBase) names.Add(t.LayerName);
                _pipelineShiftIdleSummary = string.Join(" · ", names);
            }
            else
            {
                _pipelineShiftIdleSummary = "";
            }
        }

        /// <summary>One line of a pipeline chip tooltip: a device
        /// header (present only when several controllers feed the
        /// chip's row set), an "OUTPUT ← source" mapping line, or the
        /// "+N" overflow tail. Built on the 1 s config lane.</summary>
        public sealed class PipelineTipRow
        {
            public bool IsHeader { get; init; }
            public bool IsTail { get; init; }
            /// <summary>Header / tail lane text: device label or "+N".</summary>
            public string Text { get; init; } = "";
            /// <summary>Mapping lane: the VC output label.</summary>
            public string Output { get; init; } = "";
            /// <summary>Mapping lane: feeding source(s), plus the
            /// chip-specific note (curve preset name, DZ percent).</summary>
            public string Detail { get; init; } = "";
        }

        // Tooltips cannot scroll, so the listing bounds its own height:
        // past this many mapping lines the list ends in a "+N" tail.
        private const int PipelineTipRowCap = 20;

        /// <summary>Builds one chip's tooltip listing: one line per
        /// owning row, bucketed under the primary feeding device's
        /// label when more than one device feeds the set. The mapping
        /// model carries exactly one primary device per row; extra
        /// sources hold their own labels and ride the row's source
        /// cell inline (TipSourceText), so the primary is the honest
        /// grouping key.</summary>
        private static System.Collections.Generic.IReadOnlyList<PipelineTipRow> BuildPipelineTipRows(
            System.Collections.Generic.List<MappingItem> rows,
            System.Func<MappingItem, string> note)
        {
            // Bucket by primary device label, first-seen order. Rows
            // with no primary device (config carried by an unmapped
            // target) lead the list without a header.
            var bucketDevs = new System.Collections.Generic.List<string>();
            var bucketRows = new System.Collections.Generic.List<System.Collections.Generic.List<MappingItem>>();
            foreach (var m in rows)
            {
                string dev = (m.PrimarySourceDeviceLabel ?? "").Trim();
                int idx = bucketDevs.IndexOf(dev);
                if (idx < 0)
                {
                    idx = dev.Length == 0 ? 0 : bucketDevs.Count;
                    bucketDevs.Insert(idx, dev);
                    bucketRows.Insert(idx, new System.Collections.Generic.List<MappingItem>());
                }
                bucketRows[idx].Add(m);
            }

            int named = 0;
            foreach (var d in bucketDevs) if (d.Length > 0) named++;
            bool grouped = bucketDevs.Count > 1 && named > 0;

            var tip = new System.Collections.Generic.List<PipelineTipRow>();
            int emitted = 0, overflow = 0;
            for (int b = 0; b < bucketDevs.Count; b++)
            {
                // Header only when at least one of the bucket's rows
                // will actually render below it.
                if (grouped && bucketDevs[b].Length > 0 && emitted < PipelineTipRowCap)
                    tip.Add(new PipelineTipRow { IsHeader = true, Text = bucketDevs[b] });
                foreach (var m in bucketRows[b])
                {
                    if (emitted >= PipelineTipRowCap) { overflow++; continue; }
                    string src = TipSourceText(m, bucketDevs[b]);
                    string extra = note?.Invoke(m) ?? "";
                    tip.Add(new PipelineTipRow
                    {
                        Output = m.TargetLabel ?? "",
                        Detail = extra.Length == 0 ? src
                               : src.Length == 0 ? extra
                               : src + " · " + extra,
                    });
                    emitted++;
                }
            }
            if (overflow > 0)
                tip.Add(new PipelineTipRow { IsTail = true, Text = "+" + overflow });
            return tip;
        }

        /// <summary>Source cell for one tooltip line: the primary
        /// source text plus every named extra source. An extra from a
        /// different device carries its "device: control" prefix
        /// inline, the same grammar as the preview annotation's
        /// BuildAnnotationWireRows.</summary>
        private static string TipSourceText(MappingItem m, string primaryDevice)
        {
            var parts = new System.Collections.Generic.List<string>();
            string primary = (m.SourceDisplayText ?? "").Trim();
            if (primary.Length > 0) parts.Add(primary);
            foreach (var s in m.ExtraSources)
            {
                if (s == null) continue;
                string name = (s.SelectedInput?.DisplayName ?? s.Descriptor ?? "").Trim();
                if (name.Length == 0) continue;
                string dev = (s.DisplayDeviceLabel ?? "").Trim();
                parts.Add(dev.Length > 0 && !string.Equals(dev, primaryDevice, StringComparison.Ordinal)
                    ? dev + ": " + name : name);
            }
            return string.Join(" + ", parts);
        }

        /// <summary>Content equality for tooltip listings, so the 1 s
        /// recompute only publishes a genuinely changed list.</summary>
        private static bool TipRowsEqual(
            System.Collections.Generic.IReadOnlyList<PipelineTipRow> a,
            System.Collections.Generic.IReadOnlyList<PipelineTipRow> b)
        {
            if (ReferenceEquals(a, b)) return true;
            if (a == null || b == null || a.Count != b.Count) return false;
            for (int i = 0; i < a.Count; i++)
            {
                var x = a[i];
                var y = b[i];
                if (x.IsHeader != y.IsHeader || x.IsTail != y.IsTail
                    || !string.Equals(x.Text, y.Text, StringComparison.Ordinal)
                    || !string.Equals(x.Output, y.Output, StringComparison.Ordinal)
                    || !string.Equals(x.Detail, y.Detail, StringComparison.Ordinal))
                    return false;
            }
            return true;
        }

        /// <summary>Drops every flame (Live flags) without touching the
        /// config-derived Active / Summary state. InputService.Stop
        /// calls this after tearing down the UI timer so no chip stays
        /// lit on a dead engine.</summary>
        public void ClearPipelineLiveness()
        {
            PipelineCurveLive = false;
            PipelineGyroLive = false;
            PipelineInvertLive = false;
            PipelineDeadZoneLive = false;
            PipelineShiftLive = false;
            PipelineShiftSummary = _pipelineShiftIdleSummary;
        }

        /// <summary>
        /// True when <see cref="Mappings"/> currently reflects this slot's
        /// authoritative MappingSet — i.e. <c>RefreshMappingsCore</c> has run
        /// since the MappingSet was last rebuilt. False during the window
        /// between a MappingSet rebuild (e.g. a device assignment auto-mapping
        /// a new pad) and the ViewModel reload that follows it.
        ///
        /// <para><b>Why this exists.</b> <c>SaveViewModelToPadSetting</c>
        /// (syncMappings) persists the per-VC mappings by CLEARING every slot
        /// device's PadSetting descriptors and rewriting them from
        /// <see cref="Mappings"/>. That is only lossless when <see cref="Mappings"/>
        /// is current. During an assignment the dropdown auto-selects the
        /// just-assigned device, which fires <c>OnSelectedDeviceChanged</c> →
        /// <c>SaveViewModelToPadSetting</c> a few milliseconds BEFORE
        /// <c>RefreshMappingsToViewModel</c> reloads <see cref="Mappings"/> from
        /// the freshly auto-mapped MappingSet. With a stale (empty)
        /// <see cref="Mappings"/>, the clear+rewrite wiped the new device's
        /// entire auto-map — the trace showed a DualSense going from 21 mapped
        /// descriptors to 0 in 2 ms ("assigning my DualSense to the wheel's slot
        /// only maps the Share button"). When this flag is false, the save skips
        /// the mapping clobber (the MappingSet is authoritative and already
        /// current); per-device tuning still saves.</para>
        /// </summary>
        public bool MappingsViewLoaded { get; set; }

        /// <summary>
        /// Raised after RebuildMappings completes so listeners (e.g. InputService) can
        /// reload mapping descriptors from the active PadSetting into the new MappingItems.
        /// </summary>
        public event EventHandler MappingsRebuilt;

        // ── Shift mode (Issue #61 Phase 6) ──

        /// <summary>Layer mask currently being authored in the mapping list.
        /// Defaults to <c>"Base"</c> (no shift layer selected). Setting this
        /// fires <see cref="LayerActivated"/> so InputService reloads each
        /// MappingItem from the matching layer's MappingRows.</summary>
        private string _activeLayerMask = "Base";
        public string ActiveLayerMask
        {
            get => _activeLayerMask;
            set
            {
                var v = value ?? "Base";
                if (string.Equals(_activeLayerMask, v, StringComparison.Ordinal)) return;
                LayerChanging?.Invoke(this, EventArgs.Empty);
                if (SetProperty(ref _activeLayerMask, v))
                {
                    foreach (var t in LayerTabs)
                        t.IsActive = string.Equals(t.LayerMask, v, StringComparison.Ordinal);
                    OnPropertyChanged(nameof(IsActiveLayerInheriting));
                    LayerActivated?.Invoke(this, EventArgs.Empty);
                }
            }
        }

        /// <summary>Raised when <see cref="ActiveLayerMask"/> changes. Subscribers
        /// reload per-row source data so the DataGrid reflects the picked
        /// layer's rows instead of the previous layer's.</summary>
        public event EventHandler LayerActivated;

        /// <summary>Re-reads the active layer's rows into the grid without
        /// changing which layer is active.
        ///
        /// <para>Callers that edited the active layer's rows underneath the
        /// grid used to fake a change by assigning "Base" and then the mask
        /// back. That is a no-op when the active layer IS Base, because the
        /// setter returns on equality before raising anything, so a paste or
        /// a clear on Base left the grid showing the pre-edit rows and the
        /// next save pushed those stale rows back over the edit.</para></summary>
        internal void ReloadActiveLayerRows() => LayerActivated?.Invoke(this, EventArgs.Empty);

        /// <summary>Raised before the active layer changes, while the grid still belongs to the old layer.</summary>
        public event EventHandler LayerChanging;

        /// <summary>The Lighting group's Key Colors or Zone Colors card for
        /// the selected device (#557). The page attaches it to
        /// <see cref="DeviceConfig"/> and the device's lights.</summary>
        public KeyColorsCardViewModel KeyColors { get; } = new();

        /// <summary>The Lighting group's LED Strips card for the selected device
        /// (#557). The page attaches it as it does <see cref="KeyColors"/>.</summary>
        public LedStripsCardViewModel LedStrips { get; } = new();

        /// <summary>Tab strip backing collection. Always starts with the Base
        /// tab; each shift layer authored on this slot adds an entry.
        /// Populated by <see cref="RebuildLayerTabs"/> from
        /// <c>SettingsManager.SlotMappingSets[PadIndex].ShiftActivators</c>.</summary>
        public ObservableCollection<ShiftLayerInfo> LayerTabs { get; } = new();

        /// <summary>Macro layer-scope choices (#254 A-1): a synthetic
        /// "Any layer" entry (LayerMask = "", the ungated default every
        /// pre-#254 macro carries) followed by Base and every shift layer.
        /// A DEDICATED collection rather than a LayerTabs mutation, because
        /// four other consumers read LayerTabs (the pipeline chip cycles
        /// it) and none of them may see the synthetic entry. Rebuilt
        /// alongside LayerTabs.</summary>
        public ObservableCollection<ShiftLayerInfo> MacroLayerChoices { get; } = new();

        /// <summary>A Switch Layer step's targets: Base and every shift
        /// layer, the tabs' own set. A collection of its own, reconciled in
        /// place beside <see cref="MacroLayerChoices"/> and for the same
        /// reason: the step's picker keeps its selected entry through a
        /// rebuild of the tabs.</summary>
        public ObservableCollection<ShiftLayerInfo> SwitchLayerChoices { get; } = new();

        /// <summary>True when the slot has at least one shift activator
        /// authored, i.e. at least one tab beyond Base. Drives the nested
        /// tab strip's visibility (basic users without any shift layers see
        /// the mapping list exactly as before).</summary>
        public bool HasShiftLayers => LayerTabs.Count > 1;

        /// <summary>True when the currently-active layer is a shift layer
        /// AND its activator has <c>InheritUnmapped=true</c>. Drives the
        /// per-row "Do not inherit" CheckBox visibility — that flag only
        /// has meaning on inheritance-enabled layers (in replace mode the
        /// Base row is already blocked wholesale). Recomputed by
        /// <see cref="RebuildLayerTabs"/> and on
        /// <see cref="ActiveLayerMask"/> change.</summary>
        public bool IsActiveLayerInheriting
        {
            get
            {
                if (string.Equals(_activeLayerMask, "Base", StringComparison.Ordinal))
                    return false;
                var sets = PadForge.Common.Input.SettingsManager.SlotMappingSets;
                if (PadIndex < 0 || PadIndex >= sets.Length) return false;
                var ms = sets[PadIndex];
                if (ms?.ShiftActivators == null) return false;
                foreach (var a in ms.ShiftActivators)
                {
                    if (a == null) continue;
                    if (!string.Equals(a.LayerMask, _activeLayerMask, StringComparison.Ordinal)) continue;
                    return a.InheritUnmapped;
                }
                return false;
            }
        }

        /// <summary>Rebuilds <see cref="LayerTabs"/> from the supplied
        /// activator list (which the caller pulls from
        /// <c>SettingsManager.SlotMappingSets[PadIndex].ShiftActivators</c>).
        /// Called whenever the slot's activator list changes — add, edit,
        /// delete, paste-layer. Preserves <see cref="ActiveLayerMask"/>
        /// when the active mask still exists in the new tab set, otherwise
        /// falls back to Base.</summary>
        public void RebuildLayerTabs(
            System.Collections.Generic.IReadOnlyList<PadForge.Engine.Data.ShiftActivator> activators)
        {
            LayerTabs.Clear();
            // Base flyout/tab appearance (#119) lives on the slot's MappingSet,
            // since Base has no activator. Empty name falls back to the label.
            string baseName = PadForge.Resources.Strings.Strings.Instance.Pad_Shift_BaseTabLabel;
            string baseColor = "";
            var slotSets = PadForge.Common.Input.SettingsManager.SlotMappingSets;
            if (slotSets != null && PadIndex >= 0 && PadIndex < slotSets.Length)
            {
                var slotMs = slotSets[PadIndex];
                if (slotMs != null)
                {
                    if (!string.IsNullOrEmpty(slotMs.BaseLayerName)) baseName = slotMs.BaseLayerName;
                    baseColor = slotMs.BaseColor ?? "";
                }
            }
            LayerTabs.Add(new ShiftLayerInfo
            {
                LayerMask = "Base",
                LayerName = baseName,
                Color = baseColor,
                IsActive = string.Equals(_activeLayerMask, "Base", StringComparison.Ordinal),
            });
            bool activeFound = LayerTabs[0].IsActive;
            if (activators != null)
            {
                foreach (var a in activators)
                {
                    if (a == null || string.IsNullOrEmpty(a.LayerMask)) continue;

                    // ONE TAB PER LAYER, NOT PER ACTIVATOR. A layer is
                    // identified by its LayerMask, and any number of
                    // activators may engage the same one: a hold on a bumper
                    // and a toggle on a menu item are two ways into one
                    // scope, not two scopes. Adding a tab per activator drew
                    // the same layer as several identical radio buttons, so
                    // an imported Workshop config with four ways to reach
                    // "Deactivate trackpad" showed five layers where the
                    // config declares two. Hand-authored profiles rarely hit
                    // it (one activator per layer is the usual shape), which
                    // is why it survived until a config that does.
                    //
                    // The macro-scope picker fed from these tabs below has
                    // deduped by mask since round six for the same reason.
                    // This is that rule at the level it should have been.
                    var existing = LayerTabs.FirstOrDefault(
                        t => string.Equals(t.LayerMask, a.LayerMask, StringComparison.Ordinal));
                    if (existing != null)
                    {
                        // A later activator fills in what the first left
                        // blank, so a named or colored one is not lost to
                        // an unnamed one that happened to be first.
                        if (string.Equals(existing.LayerName, existing.LayerMask, StringComparison.Ordinal)
                            && !string.IsNullOrEmpty(a.LayerName))
                            existing.LayerName = a.LayerName;
                        if (string.IsNullOrEmpty(existing.Color) && !string.IsNullOrEmpty(a.Color))
                            existing.Color = a.Color;
                        continue;
                    }

                    var info = new ShiftLayerInfo
                    {
                        LayerMask = a.LayerMask,
                        LayerName = string.IsNullOrEmpty(a.LayerName) ? a.LayerMask : a.LayerName,
                        Color = a.Color ?? "",
                        IsActive = string.Equals(_activeLayerMask, a.LayerMask, StringComparison.Ordinal),
                    };
                    if (info.IsActive) activeFound = true;
                    LayerTabs.Add(info);
                }
            }
            if (!activeFound)
            {
                // Active layer no longer exists; snap back to Base. Raise
                // LayerActivated too (audit 2026-07-25 round four, R23):
                // the direct field write skipped the event, so the tab
                // strip snapped to Base while the mapping grid kept
                // rendering the vanished layer's rows.
                _activeLayerMask = "Base";
                LayerTabs[0].IsActive = true;
                OnPropertyChanged(nameof(ActiveLayerMask));
                LayerActivated?.Invoke(this, EventArgs.Empty);
            }
            OnPropertyChanged(nameof(HasShiftLayers));
            OnPropertyChanged(nameof(IsActiveLayerInheriting));
            KeyColors.UpdateLayers(LayerTabs);

            // #254 A-1: mirror the tabs into the macro-scope picker, with
            // the "Any layer" sentinel first. Empty display name falls
            // back to the mask per the codebase-wide rule; the sentinel
            // carries its own localized label.
            // RECONCILED IN PLACE, never Clear()ed (field repro 2026-07-25).
            // Clearing made WPF drop the picker's SelectedItem, and because
            // the macro's mask had not changed, re-pushing it set SelectedValue
            // to the value the control ALREADY held. No change means no
            // re-resolution against the new item instances, so SelectedItem
            // stayed null and DisplayMemberPath had nothing to render: the
            // picker went blank over intact data and a macro that still gated
            // correctly. Keeping the instance whose LayerMask matches means the
            // selection is never lost in the first place, and ShiftLayerInfo is
            // observable so a renamed layer's new label just propagates.
            var desired = new System.Collections.Generic.List<(string Mask, string Name, string Color)>
            {
                ("", PadForge.Resources.Strings.Strings.Instance.Macro_Layer_Any, ""),
            };
            foreach (var t in LayerTabs)
            {
                // Dedupe by mask, same as the cycle stops below (round
                // six, R8): a persisted activator whose mask collides
                // with the synthetic Base (pre-round-six data; the
                // dialog now reserves "Base") would otherwise put two
                // identical-valued entries in the picker, and reducing
                // them later can drop the instance a picker has
                // selected. One entry per mask; SelectedValuePath
                // resolves by value, so one is all any picker needs.
                bool dup = false;
                foreach (var d in desired)
                    if (string.Equals(d.Mask, t.LayerMask, StringComparison.Ordinal))
                    { dup = true; break; }
                if (!dup) desired.Add((t.LayerMask, t.LayerName, t.Color));
            }
            // A Switch Layer step goes to a tab: never to "Any layer", which
            // is no layer, and to no cycle stop that has no tab. Its picker
            // has a list of its own, kept in place like the macro scope's.
            // Bound to LayerTabs, it lost its pick at the Clear() above and
            // wrote Base over the step's saved target.
            var switchTargets = desired.GetRange(1, desired.Count - 1);

            // A Cycle activator ENGAGES every stop in its ring while only
            // the first is its own LayerMask, so later stops are real,
            // engageable scopes with no tab (round four, R25a). Without
            // these entries a macro scoped to a later stop rendered a
            // blank picker and the scope could not be re-authored. The
            // mask doubles as the display name: stops carry no name of
            // their own.
            if (activators != null)
            {
                foreach (var a in activators)
                {
                    if (a == null || string.IsNullOrEmpty(a.CycleLayers)) continue;
                    foreach (var stop in a.CycleLayers.Split('|', StringSplitOptions.RemoveEmptyEntries))
                    {
                        bool present = false;
                        foreach (var d in desired)
                            if (string.Equals(d.Mask, stop, StringComparison.Ordinal))
                            { present = true; break; }
                        if (!present)
                            desired.Add((stop, stop, a.Color ?? ""));
                    }
                }
            }

            ReconcileLayerChoices(MacroLayerChoices, desired);
            ReconcileLayerChoices(SwitchLayerChoices, switchTargets);

            // #413: the menu pickers project this list, so they reconcile
            // right after it. This also covers a layer RENAME, which retags
            // Entry.LayerMask in place before landing here: the refresh
            // re-raises the menu VM's mask so its picker re-reads it.
            foreach (var mvm in Menus)
                mvm?.RefreshLayerChoices();
        }

        /// <summary>Makes a picker's list hold these entries in this order,
        /// by INDEX and in place: the instance at a position is reused, an
        /// entry that moved is moved, and only a genuine add or removal
        /// touches the collection, so the item a picker has selected is
        /// never removed.</summary>
        private static void ReconcileLayerChoices(ObservableCollection<ShiftLayerInfo> list,
            System.Collections.Generic.List<(string Mask, string Name, string Color)> desired)
        {
            for (int i = 0; i < desired.Count; i++)
            {
                var (mask, name, color) = desired[i];
                if (i < list.Count)
                {
                    var slot = list[i];
                    if (string.Equals(slot.LayerMask, mask, StringComparison.Ordinal))
                    {
                        // Same entry: refresh its label and color in place.
                        slot.LayerName = name;
                        slot.Color = color;
                        continue;
                    }
                    // A different mask now belongs here. Look for the existing
                    // instance carrying it and move that one, so a reorder does
                    // not destroy the selected item either.
                    int found = -1;
                    for (int k = i + 1; k < list.Count; k++)
                        if (string.Equals(list[k].LayerMask, mask, StringComparison.Ordinal))
                        { found = k; break; }
                    if (found >= 0)
                    {
                        list.Move(found, i);
                        list[i].LayerName = name;
                        list[i].Color = color;
                        continue;
                    }
                    list.Insert(i, new ShiftLayerInfo
                    { LayerMask = mask, LayerName = name, Color = color });
                    continue;
                }
                list.Add(new ShiftLayerInfo
                { LayerMask = mask, LayerName = name, Color = color });
            }
            // Drop any tail the new set no longer wants.
            while (list.Count > desired.Count)
                list.RemoveAt(list.Count - 1);
        }

        /// <summary>
        /// Rebuilds the Mappings collection based on the current OutputType and Extended config.
        /// Labels follow the output type's convention (Xbox / PlayStation / Extended numbered).
        /// </summary>
        public void RebuildMappings()
        {
            // The press a row waits for would go into a row that is gone.
            foreach (var row in Mappings) row.StopRecording(anySource: true);
            // A Clear names no row it drops, so the rows let go of the slot
            // here, as a row taken out alone does (OnMappingsChangedForList).
            foreach (var row in Mappings)
                if (ReferenceEquals(row.Owner, this)) row.Owner = null;
            Mappings.Clear();

            // Extended uses the dynamic Extended-style layout in v3: the
            // HIDMaestro profile defines axis/button counts and no two
            // profiles share the same layout. Xbox / PlayStation keep
            // fixed gamepad grids. KeyboardMouse and MIDI have their own
            // mapping shapes.
            if (OutputType == VirtualControllerType.KeyboardMouse)
                InitializeKeyboardMouseMappings();
            else if (OutputType == VirtualControllerType.Midi)
                InitializeMidiMappings();
            else if (OutputType == VirtualControllerType.Vr)
                InitializeVrMappings();
            else if (HasGamepadRows(OutputType))
                InitializeGamepadMappings();
            else
                InitializeRawSurfaceMappings();

            // Menus (#9 B-17) live on the same slot MappingSet the rows
            // do, so every path that rebuilds the mapping view (profile
            // apply, Workshop import, output-type change, Reset to
            // Defaults) refreshes the menu editor in the same breath.
            ReloadMenus();
            // The rumble-to-audio config (#236) shares that lifetime, so
            // the Bass Shakers group re-seeds from the set on the same paths.
            ReloadRumbleAudio();
            // The SOCD card (#240) lives on the same slot MappingSet and
            // re-seeds on the same paths.
            ReloadSocd();
            ReloadKeepAwake();

            // The rows are new objects, so whatever filter was installed no
            // longer describes them. Without this a slot switched TO Keyboard
            // + Mouse while its parked mode says Mouse Only shows all hundred
            // keyboard rows until the next keystroke in the search box (#408).
            ApplyMappingPickerFilter();

            MappingsRebuilt?.Invoke(this, EventArgs.Empty);
        }

        /// <summary>
        /// Standard gamepad mappings (21 items). Xbox → Xbox 360 labels,
        /// PlayStation → DualShock 4 labels, or the DualShock 3's on its two
        /// presets: Select and Start, and no touchpad rows.
        /// </summary>
        private void InitializeGamepadMappings()
        {
            bool isPlayStation = OutputType == VirtualControllerType.PlayStation;
            bool isDualShock3 = isPlayStation
                && PadForge.Common.Input.HMaestroProfileCatalog.IsDualShock3(ProfileId);

            // Buttons
            if (isPlayStation)
            {
                Mappings.Add(new MappingItem("\u2715", "ButtonA", MappingCategory.Buttons));
                Mappings.Add(new MappingItem("\u25CB", "ButtonB", MappingCategory.Buttons));
                Mappings.Add(new MappingItem("\u25FB", "ButtonX", MappingCategory.Buttons));
                Mappings.Add(new MappingItem("\u25B3", "ButtonY", MappingCategory.Buttons));
                Mappings.Add(new MappingItem("L1", "LeftShoulder", MappingCategory.Buttons));
                Mappings.Add(new MappingItem("R1", "RightShoulder", MappingCategory.Buttons));
                Mappings.Add(new MappingItem(MacroButtonNames.PlayStationBack(isDualShock3), "ButtonBack", MappingCategory.Buttons));
                Mappings.Add(new MappingItem(MacroButtonNames.PlayStationStart(isDualShock3), "ButtonStart", MappingCategory.Buttons));
                Mappings.Add(new MappingItem("PS", "ButtonGuide", MappingCategory.Buttons));
                Mappings.Add(new MappingItem("L3", "LeftThumbButton", MappingCategory.Buttons));
                Mappings.Add(new MappingItem("R3", "RightThumbButton", MappingCategory.Buttons));

                // Mic mute: DualSense family only (the DualShock 4 has no
                // mic button and its report has no bit for one). Same
                // gating rationale as the Xbox Series Share row: never
                // surface a slot the active profile's wire cannot carry.
                if (!string.IsNullOrEmpty(ProfileId) &&
                    ProfileId.StartsWith("dualsense", StringComparison.OrdinalIgnoreCase))
                {
                    Mappings.Add(new MappingItem(Strings.Instance.Btn_MicMute, "ButtonMute",
                        MappingCategory.Buttons, includeInMapAll: false));
                }

                // Edge extras: the rear paddle pair and the front Fn pair,
                // side-named to match the physical sources ("Left Paddle 1"
                // etc.) so mapping a real Edge onto a virtual one reads
                // one-to-one.
                if (!string.IsNullOrEmpty(ProfileId) &&
                    ProfileId.StartsWith("dualsense-edge", StringComparison.OrdinalIgnoreCase))
                {
                    Mappings.Add(new MappingItem(Strings.Instance.Btn_LeftPaddle, "LeftPaddle",
                        MappingCategory.Buttons, includeInMapAll: false));
                    Mappings.Add(new MappingItem(Strings.Instance.Btn_RightPaddle, "RightPaddle",
                        MappingCategory.Buttons, includeInMapAll: false));
                    Mappings.Add(new MappingItem(Strings.Instance.Btn_LeftFn, "LeftFunction",
                        MappingCategory.Buttons, includeInMapAll: false));
                    Mappings.Add(new MappingItem(Strings.Instance.Btn_RightFn, "RightFunction",
                        MappingCategory.Buttons, includeInMapAll: false));
                }
            }
            else
            {
                Mappings.Add(new MappingItem("A", "ButtonA", MappingCategory.Buttons));
                Mappings.Add(new MappingItem("B", "ButtonB", MappingCategory.Buttons));
                Mappings.Add(new MappingItem("X", "ButtonX", MappingCategory.Buttons));
                Mappings.Add(new MappingItem("Y", "ButtonY", MappingCategory.Buttons));
                Mappings.Add(new MappingItem(Strings.Instance.Btn_LeftShoulder, "LeftShoulder", MappingCategory.Buttons));
                Mappings.Add(new MappingItem(Strings.Instance.Btn_RightShoulder, "RightShoulder", MappingCategory.Buttons));
                Mappings.Add(new MappingItem(Strings.Instance.Btn_Back, "ButtonBack", MappingCategory.Buttons));
                Mappings.Add(new MappingItem(Strings.Instance.Btn_Start, "ButtonStart", MappingCategory.Buttons));
                Mappings.Add(new MappingItem(Strings.Instance.Btn_Guide, "ButtonGuide", MappingCategory.Buttons));

                // Share — Xbox Series profiles only. Sits after Guide,
                // before the stick buttons. HM drops the bit on profiles
                // that don't declare button 13, so limiting the UI row to
                // Series-only avoids surfacing a non-functional slot on
                // Xbox 360 / Xbox One profiles.
                if (!string.IsNullOrEmpty(ProfileId) &&
                    ProfileId.StartsWith("xbox-series-", StringComparison.OrdinalIgnoreCase))
                {
                    Mappings.Add(new MappingItem(Strings.Instance.Btn_Share, "ButtonShare", MappingCategory.Buttons,
                        includeInMapAll: false));
                }

                Mappings.Add(new MappingItem(Strings.Instance.Btn_LeftStickButton, "LeftThumbButton", MappingCategory.Buttons));
                Mappings.Add(new MappingItem(Strings.Instance.Btn_RightStickButton, "RightThumbButton", MappingCategory.Buttons));
            }

            // D-Pad
            Mappings.Add(new MappingItem(Strings.Instance.Btn_DPadUp, "DPadUp", MappingCategory.DPad));
            Mappings.Add(new MappingItem(Strings.Instance.Btn_DPadDown, "DPadDown", MappingCategory.DPad));
            Mappings.Add(new MappingItem(Strings.Instance.Btn_DPadLeft, "DPadLeft", MappingCategory.DPad));
            Mappings.Add(new MappingItem(Strings.Instance.Btn_DPadRight, "DPadRight", MappingCategory.DPad));

            // Triggers
            Mappings.Add(new MappingItem(isPlayStation ? "L2" : Strings.Instance.Btn_LeftTrigger, "LeftTrigger", MappingCategory.Triggers));
            Mappings.Add(new MappingItem(isPlayStation ? "R2" : Strings.Instance.Btn_RightTrigger, "RightTrigger", MappingCategory.Triggers));

            // Button pressure (discussion #476): only the two DualShock 3
            // presets' reports carry it.
            if (isPlayStation
                && PadForge.Common.Input.HMaestroProfileCatalog.ReportCarriesPressure(ProfileId))
                AddPressureRows();

            // Stick axes
            Mappings.Add(new MappingItem(Strings.Instance.Btn_LeftStickX, "LeftThumbAxisX", MappingCategory.LeftStick, "LeftThumbAxisXNeg"));
            Mappings.Add(new MappingItem(Strings.Instance.Btn_LeftStickY, "LeftThumbAxisY", MappingCategory.LeftStick, "LeftThumbAxisYNeg"));
            Mappings.Add(new MappingItem(Strings.Instance.Btn_RightStickX, "RightThumbAxisX", MappingCategory.RightStick, "RightThumbAxisXNeg"));
            Mappings.Add(new MappingItem(Strings.Instance.Btn_RightStickY, "RightThumbAxisY", MappingCategory.RightStick, "RightThumbAxisYNeg"));

            // Touchpad (PlayStation only, and never the DualShock 3's)
            if (isPlayStation)
            {
                // The virtual DualSense / DS4 exposes one touchpad with two
                // fingers. Labels use the explicit "Touchpad {pad} Finger
                // {finger}" format (pad 1, fingers 1-2) so the output targets
                // read the same way as the physical-device picker.
                if (!isDualShock3)
                {
                    Mappings.Add(new MappingItem(string.Format(Strings.Instance.Mapping_TouchpadFingerX_Format,     1, 1), "TouchpadX1", MappingCategory.Touchpad));
                    Mappings.Add(new MappingItem(string.Format(Strings.Instance.Mapping_TouchpadFingerY_Format,     1, 1), "TouchpadY1", MappingCategory.Touchpad));
                    Mappings.Add(new MappingItem(string.Format(Strings.Instance.Mapping_TouchpadFingerX_Format,     1, 2), "TouchpadX2", MappingCategory.Touchpad));
                    Mappings.Add(new MappingItem(string.Format(Strings.Instance.Mapping_TouchpadFingerY_Format,     1, 2), "TouchpadY2", MappingCategory.Touchpad));
                    Mappings.Add(new MappingItem(string.Format(Strings.Instance.Mapping_TouchpadFingerTouch_Format, 1, 1), "TouchpadContact1", MappingCategory.Touchpad));
                    Mappings.Add(new MappingItem(string.Format(Strings.Instance.Mapping_TouchpadFingerTouch_Format, 1, 2), "TouchpadContact2", MappingCategory.Touchpad));
                    Mappings.Add(new MappingItem(Strings.Instance.Mapping_TouchpadClick, "TouchpadClick", MappingCategory.Buttons));
                }

                // Motion passthrough — the virtual DualSense / DS4
                // exposes a 3-axis gyro + 3-axis accel HID report and
                // a DSU broadcast. These two rows let the user pick
                // which assigned device contributes each sensor stream
                // (delete a row → no contribution from that device on
                // that sub-channel). Auto-created on assignment for
                // gyro / accel-capable devices via EnsureMotionRows.
                AddMotionRows();
            }
        }

        /// <summary>The ten button pressure rows (discussion #476), after L2
        /// and R2, whose pull is their own pressure. Each reads like a
        /// trigger. They stay out of Map All: a pad without pressure has
        /// nothing to give their prompts, and the default mapping fills
        /// them for a DualShock 3 and for a DualShock 2 in a Bliss-Box
        /// port.</summary>
        private void AddPressureRows()
        {
            // The labels are the macro editor's pressure targets' too (#530).
            var targets = MappingSetMigrator.PressureTargets;
            for (int i = 0; i < targets.Count; i++)
                Mappings.Add(new MappingItem(MacroAxisTargetNames.PressureName(i), targets[i],
                    MappingCategory.Triggers, includeInMapAll: false));
        }

        /// <summary>The Motion Gyro and Motion Accelerometer rows, then the
        /// Motion Pitch, Yaw and Roll rows (#475), at the tail of every grid
        /// that carries motion (PlayStation, Nintendo, Valve). All five stay
        /// out of Map All: sensor-capable controllers fill the first two on
        /// their own, and a press-and-move sweep has nothing to give the
        /// other three. On a preset whose report carries no motion they all
        /// carry a note that only the motion server receives it.</summary>
        private void AddMotionRows()
        {
            bool noMotion = PadForge.Common.Input.HMaestroProfileCatalog.ReportCarriesNoMotion(ProfileId);
            bool noPitchRollRate = PadForge.Common.Input.HMaestroProfileCatalog.ReportCarriesNoPitchRollRate(ProfileId);
            MappingItem Row(string label, string target, string neg = null)
                => new(label, target, MappingCategory.Motion, neg, includeInMapAll: false)
                {
                    PresetCarriesNoMotion = noMotion,
                    PresetCarriesNoPitchRollRate = noPitchRollRate,
                };
            Mappings.Add(Row(Strings.Instance.Mapping_MotionGyro,  "MotionGyro"));
            Mappings.Add(Row(Strings.Instance.Mapping_MotionAccel, "MotionAccel"));
            Mappings.Add(Row(Strings.Instance.Mapping_MotionPitch, MappingSetMigrator.MotionPitchTarget, MappingSetMigrator.MotionPitchTarget + "Neg"));
            Mappings.Add(Row(Strings.Instance.Mapping_MotionYaw,   MappingSetMigrator.MotionYawTarget,   MappingSetMigrator.MotionYawTarget + "Neg"));
            Mappings.Add(Row(Strings.Instance.Mapping_MotionRoll,  MappingSetMigrator.MotionRollTarget,  MappingSetMigrator.MotionRollTarget + "Neg"));
        }

        /// <summary>
        /// MIDI mappings — labels use CC numbers for axes and Note numbers for buttons.
        /// Uses the same PadSetting property keys as gamepad so the pipeline works unchanged.
        /// </summary>
        private void InitializeMidiMappings()
        {
            var mc = MidiConfig;
            var ccNumbers = mc.GetCcNumbers();
            var noteNumbers = mc.GetNoteNumbers();

            // CC outputs — each CC is a bipolar axis with positive and negative mapping keys.
            for (int i = 0; i < mc.CcCount; i++)
                Mappings.Add(new MappingItem($"CC {ccNumbers[i]}", $"MidiCC{i}", MappingCategory.Triggers, $"MidiCC{i}Neg"));

            // Note outputs — each note is a button (Note On/Off).
            for (int i = 0; i < mc.NoteCount; i++)
                Mappings.Add(new MappingItem($"Note {noteNumbers[i]}", $"MidiNote{i}", MappingCategory.Buttons)
                {
                    PictureName = MidiSlotConfig.PitchName(noteNumbers[i]),
                });
        }

        /// <summary>
        /// VR mappings (issue #49): both SteamVR hands on one grid. Targets
        /// use the VrLayout key vocabulary ("VrL..."/"VrR...") stored in the
        /// PadSetting Vr dictionary lane. Left hand rides the LeftStick
        /// category and right hand the RightStick category for the stick
        /// axes; pulls sit under Triggers; everything else is a button.
        /// </summary>
        private void InitializeVrMappings()
        {
            // Left hand
            Mappings.Add(new MappingItem(Strings.Instance.Btn_VrLeftA, "VrLA", MappingCategory.Buttons));
            Mappings.Add(new MappingItem(Strings.Instance.Btn_VrLeftB, "VrLB", MappingCategory.Buttons));
            Mappings.Add(new MappingItem(Strings.Instance.Btn_VrLeftATouch, "VrLATouch", MappingCategory.Buttons, includeInMapAll: false));
            Mappings.Add(new MappingItem(Strings.Instance.Btn_VrLeftBTouch, "VrLBTouch", MappingCategory.Buttons, includeInMapAll: false));
            Mappings.Add(new MappingItem(Strings.Instance.Btn_VrLeftSystem, "VrLSystem", MappingCategory.Buttons));
            Mappings.Add(new MappingItem(Strings.Instance.Btn_VrLeftGripClick, "VrLGripClick", MappingCategory.Buttons));
            Mappings.Add(new MappingItem(Strings.Instance.Btn_VrLeftTriggerClick, "VrLTriggerClick", MappingCategory.Buttons));
            Mappings.Add(new MappingItem(Strings.Instance.Btn_LeftStickButton, "VrLStickClick", MappingCategory.Buttons));

            // Right hand
            Mappings.Add(new MappingItem(Strings.Instance.Btn_VrRightA, "VrRA", MappingCategory.Buttons));
            Mappings.Add(new MappingItem(Strings.Instance.Btn_VrRightB, "VrRB", MappingCategory.Buttons));
            Mappings.Add(new MappingItem(Strings.Instance.Btn_VrRightATouch, "VrRATouch", MappingCategory.Buttons, includeInMapAll: false));
            Mappings.Add(new MappingItem(Strings.Instance.Btn_VrRightBTouch, "VrRBTouch", MappingCategory.Buttons, includeInMapAll: false));
            Mappings.Add(new MappingItem(Strings.Instance.Btn_VrRightSystem, "VrRSystem", MappingCategory.Buttons));
            Mappings.Add(new MappingItem(Strings.Instance.Btn_VrRightGripClick, "VrRGripClick", MappingCategory.Buttons));
            Mappings.Add(new MappingItem(Strings.Instance.Btn_VrRightTriggerClick, "VrRTriggerClick", MappingCategory.Buttons));
            Mappings.Add(new MappingItem(Strings.Instance.Btn_RightStickButton, "VrRStickClick", MappingCategory.Buttons));

            // Pulls
            Mappings.Add(new MappingItem(Strings.Instance.Btn_LeftTrigger, "VrLTrigger", MappingCategory.Triggers));
            Mappings.Add(new MappingItem(Strings.Instance.Btn_RightTrigger, "VrRTrigger", MappingCategory.Triggers));
            Mappings.Add(new MappingItem(Strings.Instance.Btn_VrLeftGrip, "VrLGrip", MappingCategory.Triggers));
            Mappings.Add(new MappingItem(Strings.Instance.Btn_VrRightGrip, "VrRGrip", MappingCategory.Triggers));

            // Stick axes
            Mappings.Add(new MappingItem(Strings.Instance.Btn_LeftStickX, "VrLStickX", MappingCategory.LeftStick, "VrLStickXNeg"));
            Mappings.Add(new MappingItem(Strings.Instance.Btn_LeftStickY, "VrLStickY", MappingCategory.LeftStick, "VrLStickYNeg"));
            Mappings.Add(new MappingItem(Strings.Instance.Btn_RightStickX, "VrRStickX", MappingCategory.RightStick, "VrRStickXNeg"));
            Mappings.Add(new MappingItem(Strings.Instance.Btn_RightStickY, "VrRStickY", MappingCategory.RightStick, "VrRStickYNeg"));
        }

        /// <summary>
        /// Keyboard + Mouse mappings: full keyboard keys, mouse buttons, and mouse axes.
        /// Targets use "Kbm" prefix for dictionary-based PadSetting storage.
        /// Key targets: "KbmKey{vk}" where vk is the Windows virtual-key code (hex).
        /// Mouse buttons: "KbmMBtn{0-4}" (LMB, RMB, MMB, X1, X2).
        /// Mouse axes: "KbmMouseX"/"KbmMouseY" (bidirectional), "KbmScroll" (bidirectional).
        /// </summary>
        private void InitializeKeyboardMouseMappings()
        {
            // Helper to add a keyboard key mapping target
            void AddKey(string label, byte vk)
                => Mappings.Add(new MappingItem(label, $"KbmKey{vk:X2}", MappingCategory.Buttons));

            // MOUSE FIRST (#408). The keyboard block below is about 110 rows
            // and the mouse is 9, so mouse bindings used to sit under the
            // whole keyboard and anyone binding a stick to mouse look had to
            // scroll past every letter, digit, function key and numpad key to
            // reach them. Map All walks Mappings in order too, so it now
            // starts on the mouse for the same reason.

            // ── Mouse buttons ──
            Mappings.Add(new MappingItem(Strings.Instance.Mouse_LeftClick, "KbmMBtn0", MappingCategory.Buttons));
            Mappings.Add(new MappingItem(Strings.Instance.Mouse_RightClick, "KbmMBtn1", MappingCategory.Buttons));
            Mappings.Add(new MappingItem(Strings.Instance.Mouse_MiddleClick, "KbmMBtn2", MappingCategory.Buttons));
            Mappings.Add(new MappingItem(Strings.Instance.Mouse_Button4, "KbmMBtn3", MappingCategory.Buttons));
            Mappings.Add(new MappingItem(Strings.Instance.Mouse_Button5, "KbmMBtn4", MappingCategory.Buttons));

            // ── Mouse movement axes (bidirectional) ──
            Mappings.Add(new MappingItem(Strings.Instance.Mouse_X, "KbmMouseX", MappingCategory.LeftStick, negSettingName: "KbmMouseXNeg"));
            Mappings.Add(new MappingItem(Strings.Instance.Mouse_Y, "KbmMouseY", MappingCategory.LeftStick, negSettingName: "KbmMouseYNeg"));

            // ── Mouse scroll (bidirectional, visualized as Right Stick Y) ──
            Mappings.Add(new MappingItem(Strings.Instance.Mouse_Scroll, "KbmScroll", MappingCategory.RightStick, negSettingName: "KbmScrollNeg"));

            // ── Horizontal mouse scroll (issue #154, office-mouse tilt wheel) ──
            Mappings.Add(new MappingItem(Strings.Instance.Mouse_ScrollH, "KbmScrollH", MappingCategory.RightStick, negSettingName: "KbmScrollHNeg"));

            // ── Letters ──
            for (int i = 0; i < 26; i++)
                AddKey(((char)('A' + i)).ToString(), (byte)(0x41 + i));

            // ── Numbers ──
            for (int i = 0; i <= 9; i++)
                AddKey(i.ToString(), (byte)(0x30 + i));

            // ── Function keys ──
            for (int i = 1; i <= 12; i++)
                AddKey($"F{i}", (byte)(0x6F + i)); // VK_F1=0x70 .. VK_F12=0x7B

            // ── Modifiers ──
            AddKey(Strings.Instance.Key_LeftShift, 0xA0);
            AddKey(Strings.Instance.Key_RightShift, 0xA1);
            AddKey(Strings.Instance.Key_LeftCtrl, 0xA2);
            AddKey(Strings.Instance.Key_RightCtrl, 0xA3);
            AddKey(Strings.Instance.Key_LeftAlt, 0xA4);
            AddKey(Strings.Instance.Key_RightAlt, 0xA5);
            // The preview keyboard has always drawn these three and fires a
            // record request when they are clicked. With no row to receive it
            // the click was a silent no-op.
            AddKey(Strings.Instance.Key_LWin, 0x5B);
            AddKey(Strings.Instance.Key_RWin, 0x5C);
            AddKey(Strings.Instance.Key_Apps, 0x5D);

            // ── Special keys ──
            AddKey(Strings.Instance.Key_Space, 0x20);
            AddKey(Strings.Instance.Key_Enter, 0x0D);
            AddKey(Strings.Instance.Key_Escape, 0x1B);
            AddKey(Strings.Instance.Key_Tab, 0x09);
            AddKey(Strings.Instance.Key_Backspace, 0x08);
            AddKey(Strings.Instance.Key_CapsLock, 0x14);
            AddKey(Strings.Instance.Key_NumLock, 0x90);
            AddKey(Strings.Instance.Key_ScrollLock, 0x91);
            AddKey(Strings.Instance.Key_PrintScreen, 0x2C);
            AddKey(Strings.Instance.Key_Pause, 0x13);

            // ── Navigation ──
            AddKey(Strings.Instance.Key_Up, 0x26);
            AddKey(Strings.Instance.Key_Down, 0x28);
            AddKey(Strings.Instance.Key_Left, 0x25);
            AddKey(Strings.Instance.Key_Right, 0x27);
            AddKey(Strings.Instance.Key_Home, 0x24);
            AddKey(Strings.Instance.Key_End, 0x23);
            AddKey(Strings.Instance.Key_PageUp, 0x21);
            AddKey(Strings.Instance.Key_PageDown, 0x22);
            AddKey(Strings.Instance.Key_Insert, 0x2D);
            AddKey(Strings.Instance.Key_Delete, 0x2E);

            // ── Punctuation ──
            AddKey(";", 0xBA);
            AddKey("=", 0xBB);
            AddKey(",", 0xBC);
            AddKey("-", 0xBD);
            AddKey(".", 0xBE);
            AddKey("/", 0xBF);
            AddKey("`", 0xC0);
            AddKey("[", 0xDB);
            AddKey("\\", 0xDC);
            AddKey("]", 0xDD);
            AddKey("'", 0xDE);

            // ── Numpad ──
            for (int i = 0; i <= 9; i++)
                AddKey($"Num {i}", (byte)(0x60 + i));
            AddKey("Num *", 0x6A);
            AddKey("Num +", 0x6B);
            AddKey("Num -", 0x6D);
            AddKey("Num .", 0x6E);
            AddKey("Num /", 0x6F);
            // Numpad Enter's own index (RawInputListener.NumpadEnterKey). It
            // goes out as VK_RETURN with the extended flag (OutputKey).
            AddKey(string.Format(Strings.Instance.Key_Numpad, Strings.Instance.Key_Enter), 0x88);

            // ── F13-F24, the non-US and Japanese keys, media keys ──
            // Last, so the rows above keep their places. The engine's key
            // list and the SOCD list read the same table.
            foreach (byte vk in KbmExtraKeys.Vks)
                AddKey(KbmExtraKeys.Label(vk), vk);
        }

        /// <summary>Which half of a Keyboard + Mouse slot a mapping row
        /// belongs to, or null when the row is not a Keyboard + Mouse row at
        /// all. ONE classifier, called by the surface mode and by the table
        /// filter, so the two cannot drift apart the way two copies of the
        /// POV sector rule did (#408).
        ///
        /// <para>The descriptor vocabulary is the fact it reads, and it is
        /// the same vocabulary the engine dispatches on: keyboard rows are
        /// "KbmKey" plus the VK in hex, and every other Kbm row is mouse
        /// (KbmMBtn0..4, KbmMouseX/Y, KbmScroll, KbmScrollH).</para></summary>
        internal static KbmSurfaceKind? KbmSurfaceOf(string settingName)
        {
            if (string.IsNullOrEmpty(settingName)) return null;
            if (settingName.StartsWith("KbmKey", StringComparison.Ordinal))
                return KbmSurfaceKind.Keyboard;
            if (settingName.StartsWith("KbmMBtn", StringComparison.Ordinal)
                || settingName.StartsWith("KbmMouse", StringComparison.Ordinal)
                || settingName.StartsWith("KbmScroll", StringComparison.Ordinal))
                return KbmSurfaceKind.Mouse;
            return null;
        }

        /// <summary>
        /// Dynamic Extended Custom mappings — numbered buttons, sticks, triggers, POVs.
        /// Axis layout interleaves sticks and triggers: [Stick0 X,Y | Trig0 | Stick1 X,Y | Trig1 | ...].
        /// </summary>
        private void InitializeRawSurfaceMappings()
        {
            var cfg = ExtendedConfig;
            int stickCount = cfg.ThumbstickCount;
            int triggerCount = cfg.TriggerCount;

            cfg.ComputeAxisLayout(out var stickAxisX, out var stickAxisY, out var triggerAxis);

            if (_outputType == VirtualControllerType.Extended
                && MacroButtonNames.IsValveLetteredProfile(ProfileId))
            {
                // Valve rows, arranged like the gamepad grids: face diamond,
                // bumpers, View / Menu where Back / Start sit, Steam where
                // Guide sits, Quick Access, stick clicks, the two pad
                // clicks, the rear buttons, the D-pad (hat rows or button
                // rows, whichever the wire carries), then the analog
                // triggers and sticks. Every row names a ROLE; the wire
                // index behind it comes from the canonical table.
                void AddValve(string role)
                {
                    // One row per WIRE SLOT. A role that is an alias for
                    // another shares its slot, and adding it would put two
                    // rows on one RawBtn: the 2015 pad's right click is both
                    // its pad click and its right stick button, one bit
                    // doing two jobs. The table's own name gets the row, and
                    // the alias still reaches it through IndexOf, so the
                    // stick button selects and flashes that row.
                    if (Models2D.NintendoPreviewMap.ResolveAlias(ProfileId, role) != role) return;
                    int i = Models2D.NintendoPreviewMap.IndexOf(ProfileId, role);
                    if (i < 0) return;   // this pad has no such control
                    Mappings.Add(new MappingItem(
                        MacroButtonNames.RawButtonLabel(ProfileId, i + 1),
                        $"RawBtn{i}", MappingCategory.Buttons) { Role = role });
                }
                // Share is SInput's misc 1 (#584), where the Valve pads have
                // Quick Access, so a wire carries one or the other.
                foreach (var role in new[] {
                    "ButtonA", "ButtonB", "ButtonX", "ButtonY",
                    "LeftShoulder", "RightShoulder",
                    "ButtonBack", "ButtonStart", "ButtonGuide", "ButtonQuickAccess", "ButtonShare",
                    "LeftThumbButton", "RightThumbButton",
                    "LeftTouchpadClick", "RightTouchpadClick",
                    "Paddle1", "Paddle2", "Paddle3", "Paddle4",
                    "LeftGrip", "RightGrip",
                    "LeftStickTouch", "RightStickTouch",
                    "LeftGripTouch", "RightGripTouch" })
                    AddValve(role);

                foreach (var (label, role, pov) in new[] {
                    (Strings.Instance.Btn_DPadUp, "DPadUp", "RawPov0Up"),
                    (Strings.Instance.Btn_DPadDown, "DPadDown", "RawPov0Down"),
                    (Strings.Instance.Btn_DPadLeft, "DPadLeft", "RawPov0Left"),
                    (Strings.Instance.Btn_DPadRight, "DPadRight", "RawPov0Right"),
                })
                {
                    int i = Models2D.NintendoPreviewMap.IndexOf(ProfileId, role);
                    Mappings.Add(new MappingItem(label, i >= 0 ? $"RawBtn{i}" : pov, MappingCategory.DPad));
                }

                int lt = Models2D.NintendoPreviewMap.AxisIndexOf(ProfileId, "LeftTrigger");
                int rt = Models2D.NintendoPreviewMap.AxisIndexOf(ProfileId, "RightTrigger");
                Mappings.Add(new MappingItem(Strings.Instance.Btn_LeftTrigger, $"RawAxis{lt}", MappingCategory.Triggers));
                Mappings.Add(new MappingItem(Strings.Instance.Btn_RightTrigger, $"RawAxis{rt}", MappingCategory.Triggers));

                int lx = Models2D.NintendoPreviewMap.AxisIndexOf(ProfileId, "LeftThumbAxisX");
                int ly = Models2D.NintendoPreviewMap.AxisIndexOf(ProfileId, "LeftThumbAxisY");
                int rx = Models2D.NintendoPreviewMap.AxisIndexOf(ProfileId, "RightThumbAxisX");
                int ry = Models2D.NintendoPreviewMap.AxisIndexOf(ProfileId, "RightThumbAxisY");
                Mappings.Add(new MappingItem(Strings.Instance.Btn_LeftStickX, $"RawAxis{lx}", MappingCategory.LeftStick, $"RawAxis{lx}Neg"));
                Mappings.Add(new MappingItem(Strings.Instance.Btn_LeftStickY, $"RawAxis{ly}", MappingCategory.LeftStick, $"RawAxis{ly}Neg"));
                // On the 2015 pad the "right stick" is the right trackpad
                // ridden as a stick, which is how SDL and Steam treat it.
                Mappings.Add(new MappingItem(Strings.Instance.Btn_RightStickX, $"RawAxis{rx}", MappingCategory.RightStick, $"RawAxis{rx}Neg"));
                Mappings.Add(new MappingItem(Strings.Instance.Btn_RightStickY, $"RawAxis{ry}", MappingCategory.RightStick, $"RawAxis{ry}Neg"));

                // Both trackpads. Every Valve frame carries one finger per
                // pad (sLeftPad / sRightPad), so the slot's two-finger touch
                // surface splits as finger 0 = left pad, finger 1 = right
                // pad, the split ValveReportPackers.Pads makes. The clicks
                // are the raw button rows above. The plain Steam Deck preset
                // sends no trackpad, so it has no rows for them.
                if (HMaestroProfileCatalog.ReportCarriesTouchpad(ProfileId))
                {
                    Mappings.Add(new MappingItem(Strings.Instance.Mapping_LeftPadX,      "TouchpadX1",       MappingCategory.Touchpad));
                    Mappings.Add(new MappingItem(Strings.Instance.Mapping_LeftPadY,      "TouchpadY1",       MappingCategory.Touchpad));
                    Mappings.Add(new MappingItem(Strings.Instance.Mapping_LeftPadTouch,  "TouchpadContact1", MappingCategory.Touchpad));
                    Mappings.Add(new MappingItem(Strings.Instance.Mapping_RightPadX,     "TouchpadX2",       MappingCategory.Touchpad));
                    Mappings.Add(new MappingItem(Strings.Instance.Mapping_RightPadY,     "TouchpadY2",       MappingCategory.Touchpad));
                    Mappings.Add(new MappingItem(Strings.Instance.Mapping_RightPadTouch, "TouchpadContact2", MappingCategory.Touchpad));
                }

                AddMotionRows();
                return;
            }

            if (_outputType == VirtualControllerType.Nintendo)
            {
                // Nintendo rows mirror the Xbox / PlayStation tables'
                // arrangement (owner direction 2026-07-19): analogous
                // controls in analogous positions. Face diamond first in
                // POSITIONAL order (south, east, west, north = B A Y X,
                // which is also raw index order), then bumpers, the
                // Minus/Plus pair where Back/Start sit, Home where Guide
                // sits, Capture where the Series Share row sits, stick
                // clicks, D-pad, then ZL/ZR in the trigger rows'
                // position (digital buttons on this wire), then the
                // stick axes with the same labels the gamepad grids use.
                // Rows are authored by ROLE; the wire index behind each one
                // is resolved through the canonical table. This method holds
                // an ARRANGEMENT and no wire order. Writing indices here is
                // what broke the Switch 2 Pro grid: it inherited the
                // original's order, printed Minus/Plus over the D-pad and
                // Home/Capture over L/ZL, and stopped seven buttons short.
                void AddRole(string role)
                {
                    int i = Models2D.NintendoPreviewMap.IndexOf(ProfileId, role);
                    if (i < 0) return;   // this pad has no such control
                    Mappings.Add(new MappingItem(
                        MacroButtonNames.RawButtonLabel(ProfileId, i + 1),
                        $"RawBtn{i}", MappingCategory.Buttons) { Role = role });
                }
                void AddDPad(string label, string target) =>
                    Mappings.Add(new MappingItem(label, target, MappingCategory.DPad));

                AddRole("ButtonB"); AddRole("ButtonA");
                AddRole("ButtonY"); AddRole("ButtonX");
                AddRole("LeftShoulder"); AddRole("RightShoulder");
                AddRole("ButtonBack"); AddRole("ButtonStart");     // Minus Plus
                AddRole("ButtonGuide");                             // Home
                AddRole("ButtonShare");                             // Capture
                AddRole("ButtonC");                                 // Switch 2 only
                AddRole("LeftThumbButton"); AddRole("RightThumbButton");
                AddRole("LeftPaddle"); AddRole("RightPaddle");      // Switch 2 only

                // Both pads have a D-pad. The original reports it as a hat,
                // the Switch 2 Pro as four discrete buttons, so the group
                // binds whichever encoding its descriptor declares.
                foreach (var (label, role, pov) in new[]
                {
                    (Strings.Instance.Btn_DPadUp,    "DPadUp",    "RawPov0Up"),
                    (Strings.Instance.Btn_DPadDown,  "DPadDown",  "RawPov0Down"),
                    (Strings.Instance.Btn_DPadLeft,  "DPadLeft",  "RawPov0Left"),
                    (Strings.Instance.Btn_DPadRight, "DPadRight", "RawPov0Right"),
                })
                {
                    int i = Models2D.NintendoPreviewMap.IndexOf(ProfileId, role);
                    AddDPad(label, i >= 0 ? $"RawBtn{i}" : pov);
                }

                AddRole("LeftTrigger"); AddRole("RightTrigger");    // ZL ZR

                Mappings.Add(new MappingItem(Strings.Instance.Btn_LeftStickX, "RawAxis0", MappingCategory.LeftStick, "RawAxis0Neg"));
                Mappings.Add(new MappingItem(Strings.Instance.Btn_LeftStickY, "RawAxis1", MappingCategory.LeftStick, "RawAxis1Neg"));
                Mappings.Add(new MappingItem(Strings.Instance.Btn_RightStickX, "RawAxis2", MappingCategory.RightStick, "RawAxis2Neg"));
                Mappings.Add(new MappingItem(Strings.Instance.Btn_RightStickY, "RawAxis3", MappingCategory.RightStick, "RawAxis3Neg"));

                // Motion passthrough, same tail position as the
                // PlayStation grid.
                AddMotionRows();
                return;
            }

            // Stick axes (paired). Every stick past the second shares the
            // right stick's category, and every POV below the D-pad's, so
            // each row says which control it is: a pick on the picture is
            // one control's rows (#574).
            for (int i = 0; i < stickCount; i++)
            {
                var cat = i == 0 ? MappingCategory.LeftStick : MappingCategory.RightStick;
                Mappings.Add(new MappingItem(string.Format(Strings.Instance.Extended_Stick_Format, i + 1), $"RawAxis{stickAxisX[i]}", cat, $"RawAxis{stickAxisX[i]}Neg") { Control = "Stick" + i });
                Mappings.Add(new MappingItem(string.Format(Strings.Instance.Extended_StickY_Format, i + 1), $"RawAxis{stickAxisY[i]}", cat, $"RawAxis{stickAxisY[i]}Neg") { Control = "Stick" + i });
            }

            // Trigger axes (unpaired)
            for (int i = 0; i < triggerCount; i++)
                Mappings.Add(new MappingItem(string.Format(Strings.Instance.Extended_Trigger_Format, i + 1), $"RawAxis{triggerAxis[i]}", MappingCategory.Triggers));

            // Buttons. Switch Pro profiles letter each raw index in the
            // Nintendo convention (#215) through the same MacroButtonNames
            // seam the macro / menu pickers read; other profiles keep the
            // numbered labels.
            for (int i = 0; i < cfg.ButtonCount; i++)
                Mappings.Add(new MappingItem(MacroButtonNames.RawButtonLabel(ProfileId, i + 1), $"RawBtn{i}", MappingCategory.Buttons));

            // POVs
            for (int i = 0; i < cfg.PovCount; i++)
            {
                string label = cfg.PovCount == 1 ? Strings.Instance.Extended_DPad : string.Format(Strings.Instance.Extended_POV_Format, i + 1);
                Mappings.Add(new MappingItem($"{label} Up", $"RawPov{i}Up", MappingCategory.DPad) { Control = "Pov" + i });
                Mappings.Add(new MappingItem($"{label} Down", $"RawPov{i}Down", MappingCategory.DPad) { Control = "Pov" + i });
                Mappings.Add(new MappingItem($"{label} Left", $"RawPov{i}Left", MappingCategory.DPad) { Control = "Pov" + i });
                Mappings.Add(new MappingItem($"{label} Right", $"RawPov{i}Right", MappingCategory.DPad) { Control = "Pov" + i });
            }

        }

        // ═══════════════════════════════════════════════
        //  Force feedback — unchanged
        // ═══════════════════════════════════════════════

        // ═══════════════════════════════════════════════
        //  Gyro tuning (per-device, per-slot) — v3.3 SteamInput parity
        // ═══════════════════════════════════════════════

        private double _gyroSensitivityH = 1.0;
        public double GyroSensitivityH
        {
            get => _gyroSensitivityH;
            set
            {
                if (SetProperty(ref _gyroSensitivityH, Math.Clamp(value, 0.1, 10)))
                {
                    OnPropertyChanged(nameof(GyroSensitivityH_DegPerTurn));
                }
            }
        }

        private double _gyroSensitivityV = 1.0;
        public double GyroSensitivityV
        {
            get => _gyroSensitivityV;
            set
            {
                if (SetProperty(ref _gyroSensitivityV, Math.Clamp(value, 0.1, 10)))
                {
                    OnPropertyChanged(nameof(GyroSensitivityV_DegPerTurn));
                }
            }
        }

        /// <summary>Real-world readout: whole degrees of physical rotation
        /// per one full screen turn at the current H sensitivity, which its
        /// row under Sensitivity's More says (Pad_Gyro_DegPerTurn_Format).
        /// Steam-style reference, 360 at multiplier 1.0. With Units on
        /// degrees the box beside the slider shows it and takes it. The
        /// number it shows, entered again, leaves the multiplier alone.</summary>
        public double GyroSensitivityH_DegPerTurn
        {
            get => _gyroSensitivityH > 0 ? Math.Round(360.0 / _gyroSensitivityH) : 0;
            set { if (value != GyroSensitivityH_DegPerTurn) GyroSensitivityH = 360.0 / Math.Max(1, value); }
        }

        /// <summary>The same for the V sensitivity.</summary>
        public double GyroSensitivityV_DegPerTurn
        {
            get => _gyroSensitivityV > 0 ? Math.Round(360.0 / _gyroSensitivityV) : 0;
            set { if (value != GyroSensitivityV_DegPerTurn) GyroSensitivityV = 360.0 / Math.Max(1, value); }
        }

        private double _gyroDeadZoneDegPerSec = 3.0;
        public double GyroDeadZoneDegPerSec
        {
            get => _gyroDeadZoneDegPerSec;
            set => SetProperty(ref _gyroDeadZoneDegPerSec, Math.Clamp(value, 0, 30));
        }

        private double _gyroSmoothingAlpha;
        public double GyroSmoothingAlpha
        {
            get => _gyroSmoothingAlpha;
            set => SetProperty(ref _gyroSmoothingAlpha, Math.Clamp(value, 0, 0.95));
        }

        private double _gyroAcceleration;
        // Clamp 5, not 2: a Steam import can carry acceleration up to
        // clamp(0..10) x 0.5 = 5, and the Workshop fold writes it onto this
        // card. At the old 2 a folded value survived only until the Gyro group
        // first loaded it, then this setter silently degraded it on the
        // round-trip. The card is the contract, so the range covers every
        // importable value.
        public double GyroAcceleration
        {
            get => _gyroAcceleration;
            set => SetProperty(ref _gyroAcceleration, Math.Clamp(value, 0, 5));
        }

        private string _gyroOutputCurve = "Linear";
        public string GyroOutputCurve
        {
            get => _gyroOutputCurve;
            set => SetProperty(ref _gyroOutputCurve, value ?? "Linear");
        }

        /// <summary>The output curve picker's entries, one list for every
        /// slot. The Home stage readout names a stored curve from it.</summary>
        internal static readonly IReadOnlyList<GyroLabeledOption> OutputCurveChoices = new[]
        {
            new GyroLabeledOption(() => Strings.Instance.Pad_Gyro_Curve_Linear,     "Linear"),
            new GyroLabeledOption(() => Strings.Instance.Pad_Gyro_Curve_Aggressive, "Aggressive"),
            new GyroLabeledOption(() => Strings.Instance.Pad_Gyro_Curve_Relaxed,    "Relaxed"),
            new GyroLabeledOption(() => Strings.Instance.Pad_Gyro_Curve_Wide,       "Wide"),
            new GyroLabeledOption(() => Strings.Instance.Pad_Gyro_Curve_ExtraWide,  "ExtraWide"),
        };
        public IReadOnlyList<GyroLabeledOption> GyroOutputCurveOptions => OutputCurveChoices;

        private string _gyroSensitivityUnits = "Multiplier";
        public string GyroSensitivityUnits
        {
            get => _gyroSensitivityUnits;
            set
            {
                if (SetProperty(ref _gyroSensitivityUnits, value ?? "Multiplier"))
                    OnPropertyChanged(nameof(GyroSensitivityInDegrees));
            }
        }

        /// <summary>Whether the boxes beside the two sensitivity sliders show
        /// and take degrees per turn in place of the multiplier.</summary>
        public bool GyroSensitivityInDegrees => _gyroSensitivityUnits == "DegPerScreenTurn";

        public System.Collections.Generic.IReadOnlyList<GyroLabeledOption> GyroSensitivityUnitsOptions { get; } = new[]
        {
            new GyroLabeledOption(() => Strings.Instance.Pad_Gyro_Units_Multiplier,        "Multiplier"),
            new GyroLabeledOption(() => Strings.Instance.Pad_Gyro_Units_DegPerScreenTurn,  "DegPerScreenTurn"),
        };

        private double _gyroEasyAimStickThreshold;
        /// <summary>Deflection threshold of the Engage Stick (0-100%) below
        /// which gyro output is zeroed. 0 = always on (default).</summary>
        public double GyroEasyAimStickThreshold
        {
            get => _gyroEasyAimStickThreshold;
            set => SetProperty(ref _gyroEasyAimStickThreshold, Math.Clamp(value, 0, 100));
        }

        // ─── JoyShockMapper-canonextensions ───────────────────────

        private string _gyroSpace = "Local";
        public string GyroSpace
        {
            get => _gyroSpace;
            set => SetProperty(ref _gyroSpace, string.IsNullOrEmpty(value) ? "Local" : value);
        }
        /// <summary>Localized-display + stored-value pairs for the gyro
        /// space dropdown, one list for every slot. Stored value stays as the
        /// canonical English identifier so PadForge.xml round-trips are stable
        /// across locale changes. Display text is read from the strings resx.
        /// The Home stage readout names a stored space from it.</summary>
        internal static readonly IReadOnlyList<GyroLabeledOption> SpaceChoices = new[]
        {
            new GyroLabeledOption(() => Strings.Instance.Pad_Gyro_Space_Local,  "Local"),
            new GyroLabeledOption(() => Strings.Instance.Pad_Gyro_Space_Player, "Player"),
            new GyroLabeledOption(() => Strings.Instance.Pad_Gyro_Space_World,  "World"),
        };
        public IReadOnlyList<GyroLabeledOption> GyroSpaceOptions => SpaceChoices;

        // ── Grip (#392): how the controller is held, per (device, slot).
        // Stored as the canonical English identifier like GyroSpace.
        private string _motionGrip = "Pointing";
        public string MotionGrip
        {
            get => _motionGrip;
            set => SetProperty(ref _motionGrip, string.IsNullOrEmpty(value) ? "Pointing" : value);
        }

        /// <summary>True while InputService.LoadPadSettingIntoViewModel is
        /// mirroring a PadSetting into this VM (#392). PropertyChanged
        /// listeners that react to a USER edit (the MotionGrip recenter)
        /// read it to skip the load-time writes. Plain field, no
        /// notification: it is a scope marker, not a bound property.</summary>
        public bool IsLoadingPadSetting { get; set; }
        /// <summary>The grip picker's entries, one list for every slot. The
        /// Home stage readout names a stored grip from it.</summary>
        internal static readonly IReadOnlyList<GyroLabeledOption> GripChoices = new[]
        {
            new GyroLabeledOption(() => Strings.Instance.Pad_Gyro_Grip_Pointing, "Pointing"),
            new GyroLabeledOption(() => Strings.Instance.Pad_Gyro_Grip_Sideways, "Sideways"),
            new GyroLabeledOption(() => Strings.Instance.Pad_Gyro_Grip_WiiWheel, "WiiWheel"),
            new GyroLabeledOption(() => Strings.Instance.Pad_Gyro_Grip_Upright,  "Upright"),
        };
        public IReadOnlyList<GyroLabeledOption> MotionGripOptions => GripChoices;

        // ── Motion Steering (v3.4 #94) — SETTINGS for the "Motion Lean" input.
        // Motion Lean is a first-class input descriptor: the user maps it to an
        // axis from the input dropdown in Mappings, like any gyro input. This
        // card never targets or overrides an axis — the earlier design (an
        // Enable + "Steers" target that stamped MotionLeanX over the chosen
        // stick axis's existing source) replaced one input with another, which
        // no other PadForge feature does, and was removed for exactly that
        // reason. What remains is per-(slot, device) tuning: tilt deadzones and
        // grip orientation, pushed onto the device's Motion Lean sources at
        // save time (SettingsService.ApplyMotionLeanParamsToRow). ──

        /// <summary>The stick X axes this slot's output exposes, as (label, X target, Y target).
        /// Per-stick steering (Winding / Angle) resolves its target against this
        /// one list, so a standard gamepad (Left/Right), an Extended custom layout (one entry
        /// per thumbstick, using the same interleaved axis layout the rest of the Extended
        /// pipeline uses) and Keyboard + Mouse (the mouse, then the scroll wheel) go through
        /// the same code. An entry's place in it is the index of its stick card.</summary>
        public IReadOnlyList<(string Label, string XTarget, string YTarget)> GetSteerableSticks()
        {
            var list = new List<(string, string, string)>();
            if (OutputType is VirtualControllerType.Extended
                or VirtualControllerType.Nintendo)
            {
                ExtendedConfig.ComputeAxisLayout(out var sx, out var sy, out _);
                for (int g = 0; g < sx.Length && g < sy.Length; g++)
                {
                    string label = (g < StickConfigs.Count ? StickConfigs[g].Title : null)
                        ?? string.Format(Strings.Instance.Extended_Stick_Format, g + 1);
                    list.Add((label, $"RawAxis{sx[g]}", $"RawAxis{sy[g]}"));
                }
            }
            else if (OutputType == VirtualControllerType.KeyboardMouse)
            {
                list.Add((Strings.Instance.Pad_MouseMovement, "KbmMouseX", "KbmMouseY"));
                list.Add((Strings.Instance.Stick_ScrollWheel, "KbmScrollH", "KbmScroll"));
            }
            else
            {
                list.Add((Strings.Instance.Btn_LeftStickX,  "LeftThumbAxisX",  "LeftThumbAxisY"));
                list.Add((Strings.Instance.Btn_RightStickX, "RightThumbAxisX", "RightThumbAxisY"));
            }
            return list;
        }

        private double _motionSteerInnerDz = 15;
        public double MotionSteerInnerDz { get => _motionSteerInnerDz; set => SetProperty(ref _motionSteerInnerDz, Math.Clamp(value, 0, 179)); }
        private double _motionSteerOuterDz = 135;
        public double MotionSteerOuterDz { get => _motionSteerOuterDz; set => SetProperty(ref _motionSteerOuterDz, Math.Clamp(value, 0, 179)); }

        private static readonly string[] MotionSteerOrientValues = { "Forward", "Left", "Right", "Backward" };
        private int _motionSteerOrientIndex;
        public int MotionSteerOrientIndex
        {
            get => _motionSteerOrientIndex;
            set { if (SetProperty(ref _motionSteerOrientIndex, Math.Clamp(value, 0, 3))) OnPropertyChanged(nameof(MotionSteerOrient)); }
        }
        public string MotionSteerOrient => MotionSteerOrientValues[Math.Clamp(_motionSteerOrientIndex, 0, 3)];
        public void SetMotionSteerOrient(string o)
        {
            int i = System.Array.IndexOf(MotionSteerOrientValues, o ?? "Forward");
            MotionSteerOrientIndex = i >= 0 ? i : 0;
        }

        private RelayCommand _resetMotionSteerInnerCommand, _resetMotionSteerOuterCommand,
            _resetMotionSteerOrientCommand, _resetMotionSteerAllCommand;
        public RelayCommand ResetMotionSteerInnerCommand => _resetMotionSteerInnerCommand ??= new RelayCommand(() => MotionSteerInnerDz = 15);
        public RelayCommand ResetMotionSteerOuterCommand => _resetMotionSteerOuterCommand ??= new RelayCommand(() => MotionSteerOuterDz = 135);
        public RelayCommand ResetMotionSteerOrientCommand => _resetMotionSteerOrientCommand ??= new RelayCommand(() => MotionSteerOrientIndex = 0);
        public RelayCommand ResetMotionSteerAllCommand => _resetMotionSteerAllCommand ??= new RelayCommand(() =>
        {
            MotionSteerInnerDz = 15; MotionSteerOuterDz = 135; MotionSteerOrientIndex = 0;
        });

        // ── Gyro Tilt envelope (#292) ──
        // Per-(slot, device) lens over the "Gyro Tilt X/Y" sources: the
        // save pipeline stamps these onto every tilt source
        // (ApplyGyroTiltParamsToRow, the Motion Steering push pattern) and
        // persists them in the PadSetting extended-mapping bag
        // ("GyroTilt*" keys). 25 is the modal Steam-corpus deflection max.
        // The slider and the clamp below both stop at 90, the most an
        // arc-sine tilt reading can express, so the corpus outliers (113)
        // hold at 90.
        private double _gyroTiltRangeDeg = 25;
        /// <summary>Full-deflection tilt angle. Capped at 90 because that is
        /// what the reading can express: the angle comes from an arc sine of
        /// one gravity component, so a wider range never reaches full
        /// deflection and folds back past 90. The slider already stopped
        /// there; this clamp let a hand-edited or imported profile past it.</summary>
        public double GyroTiltRangeDeg { get => _gyroTiltRangeDeg; set => SetProperty(ref _gyroTiltRangeDeg, Math.Clamp(value, 1, 90)); }
        private double _gyroTiltInnerDz;
        public double GyroTiltInnerDz { get => _gyroTiltInnerDz; set => SetProperty(ref _gyroTiltInnerDz, Math.Clamp(value, 0, 89)); }

        private RelayCommand _resetGyroTiltRangeCommand, _resetGyroTiltInnerCommand, _resetGyroTiltAllCommand;
        public RelayCommand ResetGyroTiltRangeCommand => _resetGyroTiltRangeCommand ??= new RelayCommand(() => GyroTiltRangeDeg = 25);
        public RelayCommand ResetGyroTiltInnerCommand => _resetGyroTiltInnerCommand ??= new RelayCommand(() => GyroTiltInnerDz = 0);
        public RelayCommand ResetGyroTiltAllCommand => _resetGyroTiltAllCommand ??= new RelayCommand(() =>
        {
            GyroTiltRangeDeg = 25; GyroTiltInnerDz = 0;
        });

        // ── Flick Stick tuning (#225, wave 4a) ──
        // Per-(slot, device) lens over the "Flick Stick ..." sources in this
        // slot's KBM mapping set: the save pipeline stamps these onto every
        // flick source (ApplyFlickStickParamsToRow, the Motion Steering push
        // pattern) and persists them in the PadSetting extended-mapping bag
        // ("FlickStick*" keys). Defaults mirror the MappingSource ParamFlick*
        // defaults (JSM-grounded; see MappingSource.cs).
        private double _flickCountsPer360 = 14400;
        public double FlickCountsPer360 { get => _flickCountsPer360; set => SetProperty(ref _flickCountsPer360, Math.Clamp(value, 100, 100000)); }
        private double _flickTime = 0.1;
        public double FlickTime { get => _flickTime; set => SetProperty(ref _flickTime, Math.Clamp(value, 0.01, 2.0)); }
        private double _flickThreshold = 0.9;
        public double FlickThreshold { get => _flickThreshold; set => SetProperty(ref _flickThreshold, Math.Clamp(value, 0.1, 1.0)); }
        private double _flickSnapStrength = 1.0;
        public double FlickSnapStrength { get => _flickSnapStrength; set => SetProperty(ref _flickSnapStrength, Math.Clamp(value, 0.0, 1.0)); }
        private double _flickForwardDeadzone;
        public double FlickForwardDeadzone { get => _flickForwardDeadzone; set => SetProperty(ref _flickForwardDeadzone, Math.Clamp(value, 0.0, 180.0)); }
        private double _flickSmoothing = -1;
        public double FlickSmoothing { get => _flickSmoothing; set => SetProperty(ref _flickSmoothing, Math.Clamp(value, -1.0, 0.5)); }
        // Steam's flickstick "rotation": the whole input map turns, so the
        // offset lands on the flick angle before snapping. Range is one full
        // turn either way, which is what the engine's re-wrap accepts.
        private double _flickRotationOffset;
        public double FlickRotationOffset { get => _flickRotationOffset; set => SetProperty(ref _flickRotationOffset, Math.Clamp(value, -180.0, 180.0)); }
        private bool _flickOnEngage;
        public bool FlickOnEngage { get => _flickOnEngage; set => SetProperty(ref _flickOnEngage, value); }

        // Snap mode as a Tag-backed string (the GyroEngageStickSide combo
        // pattern), value set = SourceKindRuntime.FlickSnapIntervalRad's.
        private string _flickSnapMode = "None";
        public string FlickSnapMode
        {
            get => _flickSnapMode;
            set => SetProperty(ref _flickSnapMode, string.IsNullOrEmpty(value) ? "None" : value);
        }

        private RelayCommand _resetFlickCountsPer360Command, _resetFlickTimeCommand,
            _resetFlickThresholdCommand, _resetFlickSnapModeCommand, _resetFlickSnapStrengthCommand,
            _resetFlickForwardDeadzoneCommand, _resetFlickSmoothingCommand, _resetFlickOnEngageCommand,
            _resetFlickRotationOffsetCommand,
            _resetFlickStickCardCommand;
        public RelayCommand ResetFlickCountsPer360Command => _resetFlickCountsPer360Command ??= new RelayCommand(() => FlickCountsPer360 = 14400);
        public RelayCommand ResetFlickTimeCommand => _resetFlickTimeCommand ??= new RelayCommand(() => FlickTime = 0.1);
        public RelayCommand ResetFlickThresholdCommand => _resetFlickThresholdCommand ??= new RelayCommand(() => FlickThreshold = 0.9);
        public RelayCommand ResetFlickSnapModeCommand => _resetFlickSnapModeCommand ??= new RelayCommand(() => FlickSnapMode = "None");
        public RelayCommand ResetFlickSnapStrengthCommand => _resetFlickSnapStrengthCommand ??= new RelayCommand(() => FlickSnapStrength = 1.0);
        public RelayCommand ResetFlickForwardDeadzoneCommand => _resetFlickForwardDeadzoneCommand ??= new RelayCommand(() => FlickForwardDeadzone = 0);
        public RelayCommand ResetFlickSmoothingCommand => _resetFlickSmoothingCommand ??= new RelayCommand(() => FlickSmoothing = -1);
        public RelayCommand ResetFlickRotationOffsetCommand => _resetFlickRotationOffsetCommand ??= new RelayCommand(() => FlickRotationOffset = 0);
        public RelayCommand ResetFlickOnEngageCommand => _resetFlickOnEngageCommand ??= new RelayCommand(() => FlickOnEngage = false);
        public RelayCommand ResetFlickStickCardCommand => _resetFlickStickCardCommand ??= new RelayCommand(() =>
        {
            FlickCountsPer360 = 14400; FlickTime = 0.1; FlickThreshold = 0.9;
            FlickSnapMode = "None"; FlickSnapStrength = 1.0; FlickForwardDeadzone = 0;
            FlickSmoothing = -1; FlickOnEngage = false; FlickRotationOffset = 0;
        });

        /// <summary>The Both Sticks card's Reset All (the sections pass of
        /// #574): Steering Lock Feedback and Flick Stick, the two features
        /// both sticks share.</summary>
        private RelayCommand _resetBothSticksCommand;
        public RelayCommand ResetBothSticksCommand => _resetBothSticksCommand ??= new RelayCommand(() =>
        {
            ResetSteeringLockAllCommand.Execute(null);
            ResetFlickStickCardCommand.Execute(null);
        });

        private double _gyroPlayerSpaceYawRelaxFactor = 1.41;
        public double GyroPlayerSpaceYawRelaxFactor
        {
            get => _gyroPlayerSpaceYawRelaxFactor;
            set => SetProperty(ref _gyroPlayerSpaceYawRelaxFactor, Math.Clamp(value, 1.0, 2.0));
        }

        private double _gyroWorldSpaceSideReductionThreshold = 0.125;
        public double GyroWorldSpaceSideReductionThreshold
        {
            get => _gyroWorldSpaceSideReductionThreshold;
            set => SetProperty(ref _gyroWorldSpaceSideReductionThreshold, Math.Clamp(value, 0.0, 0.5));
        }

        private double _gyroTighteningThresholdDegPerSec = 3.0;
        public double GyroTighteningThresholdDegPerSec
        {
            get => _gyroTighteningThresholdDegPerSec;
            set => SetProperty(ref _gyroTighteningThresholdDegPerSec, Math.Clamp(value, 0, 30));
        }

        private double _gyroSmoothingThresholdDegPerSec = 8.0;
        public double GyroSmoothingThresholdDegPerSec
        {
            get => _gyroSmoothingThresholdDegPerSec;
            set => SetProperty(ref _gyroSmoothingThresholdDegPerSec, Math.Clamp(value, 0, 30));
        }

        private double _gyroSmoothingWindowMs = 50;
        public double GyroSmoothingWindowMs
        {
            get => _gyroSmoothingWindowMs;
            set => SetProperty(ref _gyroSmoothingWindowMs, Math.Clamp(value, 10, 200));
        }

        private double _gyroRealWorldCalibration;
        public double GyroRealWorldCalibration
        {
            get => _gyroRealWorldCalibration;
            set => SetProperty(ref _gyroRealWorldCalibration, Math.Clamp(value, 0, 2));
        }

        private string _gyroAimEngageButton = "";
        public string GyroAimEngageButton
        {
            get => _gyroAimEngageButton;
            set
            {
                if (SetProperty(ref _gyroAimEngageButton, value ?? ""))
                    OnPropertyChanged(nameof(GyroAimEngageSelectedInput));
            }
        }

        private string _gyroAimEngageDeviceGuid = "";
        public string GyroAimEngageDeviceGuid
        {
            get => _gyroAimEngageDeviceGuid;
            set
            {
                if (SetProperty(ref _gyroAimEngageDeviceGuid, value ?? ""))
                    OnPropertyChanged(nameof(GyroAimEngageSelectedInput));
            }
        }

        private string _gyroAimEngageMode = "Hold";
        /// <summary>"Hold" (default) — gyro fires while the engage button
        /// is held. "Toggle" — each rising edge flips a sticky per-slot
        /// engaged bit. OR-combined with the SetGyroEngaged macro action's
        /// bit at the gyro evaluator. Per-(device, slot) like the rest of
        /// the gyro tuning, but the runtime state itself is per-slot
        /// volatile and resets on profile switch.</summary>
        public string GyroAimEngageMode
        {
            get => _gyroAimEngageMode;
            set => SetProperty(ref _gyroAimEngageMode, string.IsNullOrEmpty(value) ? "Hold" : value);
        }

        private string _gyroEngageStickSide = "Right";
        /// <summary>Which stick's deflection drives the Easy-Aim threshold
        /// gate (issue #120): "Right" (default), "Left", or "Either" (the
        /// larger of the two). Empty collapses to "Right" so old profiles
        /// keep their original right-stick behavior.</summary>
        public string GyroEngageStickSide
        {
            get => _gyroEngageStickSide;
            set => SetProperty(ref _gyroEngageStickSide, string.IsNullOrEmpty(value) ? "Right" : value);
        }

        private string _gyroEngageStickDirection = "Full";
        /// <summary>Which component of the engage stick(s) drives the
        /// Easy-Aim threshold gate (issue #120): "Full" (default, radial),
        /// "X"/"Y", or "XNeg"/"XPos"/"YNeg"/"YPos". Empty collapses to
        /// "Full" so old profiles keep their original radial behavior.</summary>
        public string GyroEngageStickDirection
        {
            get => _gyroEngageStickDirection;
            set => SetProperty(ref _gyroEngageStickDirection, string.IsNullOrEmpty(value) ? "Full" : value);
        }

        /// <summary>Tells the view to re-resolve
        /// <see cref="GyroAimEngageSelectedInput"/> after
        /// <see cref="SlotAvailableInputs"/> is populated. Called by
        /// InputService.PopulateAvailableInputs after rebuilding the
        /// slot's cross-device input list — without it, the picker
        /// stays empty until the user reselects.</summary>
        public void OnGyroAimEngageSelectedInputRefresh()
            => OnPropertyChanged(nameof(GyroAimEngageSelectedInput));

        /// <summary>InputChoice projection over the
        /// <see cref="GyroAimEngageButton"/> + <see cref="GyroAimEngageDeviceGuid"/>
        /// pair. Getter resolves the matching entry in
        /// <see cref="SlotAvailableInputs"/>; setter writes both
        /// backing strings atomically. Returning null collapses the
        /// ComboBox to its placeholder. Wired by the Aim Engage
        /// cross-device picker in the Gyro group.</summary>
        public InputChoice GyroAimEngageSelectedInput
        {
            get
            {
                if (string.IsNullOrEmpty(_gyroAimEngageButton)) return null;
                return PadForge.Common.MappingDisplayResolver.FindChoiceOnDevice(
                    SlotAvailableInputs, _gyroAimEngageButton, _gyroAimEngageDeviceGuid);
            }
            set
            {
                // Ignore a null write-back from the ComboBox's TwoWay
                // binding. The picker's SelectedItem goes to null any time
                // the getter can't find the current (descriptor, deviceGuid)
                // in SlotAvailableInputs — which happens whenever
                // LoadPadSettingToViewModel runs before PopulateAvailableInputs
                // has rebuilt the list for the newly-selected device.
                // Treating that transient null as "the user picked nothing"
                // silently wipes the saved Aim Engage binding on every
                // device switch / restart. The Reset button (Pad page
                // convention) is the only sanctioned clear path.
                if (value == null) return;
                // A recording under way ends, as at a second press of Record,
                // or the next press would replace the pick.
                if (GyroAimEngageRecording) FireGyroAimEngageRecord();
                GyroAimEngageButton = PadForge.Common.Input.InputManager.PressPick(value.Descriptor, value.DeviceGuid);
                GyroAimEngageDeviceGuid = value.DeviceGuid ?? "";
            }
        }

        private bool _gyroInvertPitch;
        public bool GyroInvertPitch
        {
            get => _gyroInvertPitch;
            set => SetProperty(ref _gyroInvertPitch, value);
        }

        private bool _gyroCompassYaw;
        /// <summary>Compass-anchored yaw (#271 item 5, Switch 2
        /// magnetometer devices). Requires a stored magnetometer
        /// calibration to take effect.</summary>
        public bool GyroCompassYaw
        {
            get => _gyroCompassYaw;
            set => SetProperty(ref _gyroCompassYaw, value);
        }

        private bool _gyroSimulation;
        /// <summary>Simulated pitch and roll (#472): a DualShock 3 reads the
        /// two gyro axes it lacks from its accelerometer.</summary>
        public bool GyroSimulation
        {
            get => _gyroSimulation;
            set => SetProperty(ref _gyroSimulation, value);
        }

        private double _gyroSimulationSmoothingMs = PadForge.Engine.SimulatedGyro.DefaultSmoothingMs;
        /// <summary>The simulation's smoothing time constant, ms.</summary>
        public double GyroSimulationSmoothingMs
        {
            get => _gyroSimulationSmoothingMs;
            set => SetProperty(ref _gyroSimulationSmoothingMs, double.IsFinite(value)
                ? Math.Clamp(value, PadForge.Engine.SimulatedGyro.MinSmoothingMs, PadForge.Engine.SimulatedGyro.MaxSmoothingMs)
                : PadForge.Engine.SimulatedGyro.DefaultSmoothingMs);
        }

        // What the last press of Calibrate Magnetometer did, and for which
        // device: its capture runs, or was stored at this time, or was not.
        // A device has one capture whichever controller's page it was started
        // on, so the pages share this.
        private static Guid _magCalDevice;
        private static bool _magCalRuns;
        private static DateTime? _magCalStored;
        private bool IsMagCalDevice => _magCalDevice != Guid.Empty && _magCalDevice == SelectedMappedDevice?.InstanceGuid;

        /// <summary>True while the figure-8 magnetometer capture of the
        /// selected device runs (drives the Calibrate button's label
        /// swap).</summary>
        public bool MagCalibrating => IsMagCalDevice && _magCalRuns;

        /// <summary>How the selected device's capture ended, beside the
        /// button: when its calibration was stored, or that it was not done
        /// and the one before it stays. Empty until one ends.</summary>
        public string MagCalibrationLabel
            => !IsMagCalDevice || _magCalRuns ? ""
             : _magCalStored is { } at ? string.Format(Strings.Instance.Settings_GyroLastCalibrated_Format, at)
             : Strings.Instance.Automation_Result_NotDone;

        private void RaiseMagCalibration()
        {
            OnPropertyChanged(nameof(MagCalibrating));
            OnPropertyChanged(nameof(MagCalibrationLabel));
        }

        /// <summary>Wired by InputService: toggles the magnetometer
        /// calibration capture for a device GUID, returns null while
        /// capturing and whether it was stored once it ends.</summary>
        public static Func<Guid, bool?> MagCalibrationToggle { get; set; }

        private RelayCommand _magCalibrateCommand;
        public RelayCommand MagCalibrateCommand =>
            _magCalibrateCommand ??= new RelayCommand(() =>
            {
                var dev = SelectedMappedDevice;
                var toggle = MagCalibrationToggle;
                if (dev == null || dev.InstanceGuid == Guid.Empty || toggle == null) return;
                bool? stored = toggle(dev.InstanceGuid);
                _magCalDevice = dev.InstanceGuid;
                _magCalRuns = stored == null;
                _magCalStored = stored == true ? DateTime.Now : null;
                RaiseMagCalibration();
            });

        private bool _gyroInvertYaw;
        public bool GyroInvertYaw
        {
            get => _gyroInvertYaw;
            set => SetProperty(ref _gyroInvertYaw, value);
        }

        private bool _gyroInvertRoll;
        public bool GyroInvertRoll
        {
            get => _gyroInvertRoll;
            set => SetProperty(ref _gyroInvertRoll, value);
        }

        // Default false: a user expects a clean passthrough — the
        // virtual controller hands the game the raw sensor reading.
        // Checking it routes the Gyro group's tuning (deadzone, sens,
        // smoothing, response curve, invert) through the passthrough
        // too, in addition to gyro-as-mapping-source reads.
        private bool _gyroApplyTuningToPassthrough = false;
        public bool GyroApplyTuningToPassthrough
        {
            get => _gyroApplyTuningToPassthrough;
            set
            {
                if (SetProperty(ref _gyroApplyTuningToPassthrough, value))
                    OnPropertyChanged(nameof(GyroPassthroughRaw));
            }
        }

        /// <summary>Motion Passthrough's other choice, Raw: the game reads
        /// the calibrated motion and tunes it itself. It is the inverse of
        /// <see cref="GyroApplyTuningToPassthrough"/>, for the Gyro card's
        /// two-way switch, Raw or Tuned (the sections pass of #574). Raw
        /// chosen turns the tuning off. The switch's other choice going off
        /// writes nothing: choosing Tuned is what turns it on.</summary>
        public bool GyroPassthroughRaw
        {
            get => !_gyroApplyTuningToPassthrough;
            set
            {
                if (value) GyroApplyTuningToPassthrough = false;
            }
        }

        // Live calibrated rate readouts (deg/s) of the device picked under
        // Driven by (InputService.ShowDeviceMotion), zero while it reads none.
        private double _gyroLiveRatePitch;
        public double GyroLiveRatePitch { get => _gyroLiveRatePitch; set => SetProperty(ref _gyroLiveRatePitch, value); }
        private double _gyroLiveRateYaw;
        public double GyroLiveRateYaw   { get => _gyroLiveRateYaw;   set => SetProperty(ref _gyroLiveRateYaw,   value); }
        private double _gyroLiveRateRoll;
        public double GyroLiveRateRoll  { get => _gyroLiveRateRoll;  set => SetProperty(ref _gyroLiveRateRoll,  value); }

        // Live accelerometer readout (g-units) — refreshed alongside the
        // gyro live rates above. No bias subtraction (no accel tuning
        // chain exists in PadForge); the value reflects the raw sensor
        // reading scaled to g-units so the user can verify the
        // controller is oriented as they expect.
        private double _accelLiveX;
        public double AccelLiveX { get => _accelLiveX; set => SetProperty(ref _accelLiveX, value); }
        private double _accelLiveY;
        public double AccelLiveY { get => _accelLiveY; set => SetProperty(ref _accelLiveY, value); }
        private double _accelLiveZ;
        public double AccelLiveZ { get => _accelLiveZ; set => SetProperty(ref _accelLiveZ, value); }

        private string _gyroCalibrationLabel = "";
        public string GyroCalibrationLabel
        {
            get => _gyroCalibrationLabel;
            set => SetProperty(ref _gyroCalibrationLabel, value);
        }

        /// <summary>UTC gate before which the 30 Hz pad tick must not
        /// overwrite <see cref="GyroCalibrationLabel"/> (round seven, R1).
        /// The manual Calibrate flow owns the label while a pass runs and
        /// briefly after a rejection: the tick pushes the memoized
        /// timestamp label unconditionally, which otherwise clobbers
        /// "Calibrating…" within one frame and makes a motion-rejected
        /// run pixel-identical to nothing happening.</summary>
        [System.Xml.Serialization.XmlIgnore]
        public DateTime GyroCalibrationLabelHoldUntilUtc { get; set; }

        /// <summary>Bumped by Reset Calibration so an in-flight manual run
        /// knows its result was voided (round nine, R5). Reset ignores the
        /// busy flag by design (the user may want to abandon a run), and
        /// without this the aborted manual pass pinned "Couldn't
        /// calibrate" for five seconds over a profile that had just been
        /// reset or re-calibrated. Same idiom as the auto latch's run
        /// token and the handler's selection re-validation.</summary>
        [System.Xml.Serialization.XmlIgnore]
        public int GyroCalibrationGeneration { get; set; }

        /// <summary>Raised when the user clicks Calibrate Gyro on the
        /// Pad page's Gyro group. MainWindow wires the handler to
        /// InputService.GyroCalibrator.RecalibrateAsync against the
        /// slot's selected mapped device.</summary>
        public event EventHandler GyroCalibrateRequested;
        public void FireGyroCalibrate() => GyroCalibrateRequested?.Invoke(this, EventArgs.Empty);

        public event EventHandler GyroResetCalibrationRequested;
        public void FireGyroResetCalibration() => GyroResetCalibrationRequested?.Invoke(this, EventArgs.Empty);

        private RelayCommand _gyroCalibrateCommand;
        public RelayCommand GyroCalibrateCommand
            => _gyroCalibrateCommand ??= new RelayCommand(FireGyroCalibrate);

        private RelayCommand _gyroResetCalibrationCommand;
        public RelayCommand GyroResetCalibrationCommand
            => _gyroResetCalibrationCommand ??= new RelayCommand(FireGyroResetCalibration);

        // ─── Per-row reset commands. Each restores ONE field to its
        //     default so the user can revert a single tweak without
        //     clobbering the rest of the gyro tuning. Matches the
        //     per-control reset-button convention used across the
        //     Triggers / AT / Lighting groups. ───
        private RelayCommand _resetGyroSpaceCommand;
        public RelayCommand ResetGyroSpaceCommand =>
            _resetGyroSpaceCommand ??= new RelayCommand(() => GyroSpace = "Local");
        private RelayCommand _resetMotionGripCommand;
        public RelayCommand ResetMotionGripCommand =>
            _resetMotionGripCommand ??= new RelayCommand(() => MotionGrip = "Pointing");

        private RelayCommand _resetGyroSensitivityHCommand;
        public RelayCommand ResetGyroSensitivityHCommand =>
            _resetGyroSensitivityHCommand ??= new RelayCommand(() => GyroSensitivityH = 1.0);

        private RelayCommand _resetGyroSensitivityVCommand;
        public RelayCommand ResetGyroSensitivityVCommand =>
            _resetGyroSensitivityVCommand ??= new RelayCommand(() => GyroSensitivityV = 1.0);

        private RelayCommand _resetGyroSensitivityUnitsCommand;
        public RelayCommand ResetGyroSensitivityUnitsCommand =>
            _resetGyroSensitivityUnitsCommand ??= new RelayCommand(() => GyroSensitivityUnits = "Multiplier");

        private RelayCommand _resetGyroInvertPitchCommand;
        public RelayCommand ResetGyroInvertPitchCommand =>
            _resetGyroInvertPitchCommand ??= new RelayCommand(() => GyroInvertPitch = false);

        private RelayCommand _resetGyroCompassYawCommand;
        public RelayCommand ResetGyroCompassYawCommand =>
            _resetGyroCompassYawCommand ??= new RelayCommand(() => GyroCompassYaw = false);

        private RelayCommand _resetGyroSimulationCommand, _resetGyroSimulationSmoothingCommand, _resetGyroSimulationCardCommand;
        public RelayCommand ResetGyroSimulationCommand =>
            _resetGyroSimulationCommand ??= new RelayCommand(() => GyroSimulation = false);
        public RelayCommand ResetGyroSimulationSmoothingCommand =>
            _resetGyroSimulationSmoothingCommand ??= new RelayCommand(() =>
                GyroSimulationSmoothingMs = PadForge.Engine.SimulatedGyro.DefaultSmoothingMs);
        public RelayCommand ResetGyroSimulationCardCommand =>
            _resetGyroSimulationCardCommand ??= new RelayCommand(() =>
            {
                GyroSimulation = false;
                GyroSimulationSmoothingMs = PadForge.Engine.SimulatedGyro.DefaultSmoothingMs;
            });

        private RelayCommand _resetGyroInvertYawCommand;
        public RelayCommand ResetGyroInvertYawCommand =>
            _resetGyroInvertYawCommand ??= new RelayCommand(() => GyroInvertYaw = false);

        private RelayCommand _resetGyroInvertRollCommand;
        public RelayCommand ResetGyroInvertRollCommand =>
            _resetGyroInvertRollCommand ??= new RelayCommand(() => GyroInvertRoll = false);

        private RelayCommand _resetGyroApplyToPassthroughCommand;
        public RelayCommand ResetGyroApplyToPassthroughCommand =>
            _resetGyroApplyToPassthroughCommand ??= new RelayCommand(() => GyroApplyTuningToPassthrough = false);

        private RelayCommand _resetGyroRealWorldCalibrationCommand;
        public RelayCommand ResetGyroRealWorldCalibrationCommand =>
            _resetGyroRealWorldCalibrationCommand ??= new RelayCommand(() => GyroRealWorldCalibration = 0);

        private RelayCommand _resetGyroDeadZoneCommand;
        public RelayCommand ResetGyroDeadZoneCommand =>
            _resetGyroDeadZoneCommand ??= new RelayCommand(() => GyroDeadZoneDegPerSec = 3.0);

        private RelayCommand _resetGyroTighteningCommand;
        public RelayCommand ResetGyroTighteningCommand =>
            _resetGyroTighteningCommand ??= new RelayCommand(() => GyroTighteningThresholdDegPerSec = 3.0);

        private RelayCommand _resetGyroSmoothingThresholdCommand;
        public RelayCommand ResetGyroSmoothingThresholdCommand =>
            _resetGyroSmoothingThresholdCommand ??= new RelayCommand(() => GyroSmoothingThresholdDegPerSec = 8.0);

        private RelayCommand _resetGyroSmoothingWindowCommand;
        public RelayCommand ResetGyroSmoothingWindowCommand =>
            _resetGyroSmoothingWindowCommand ??= new RelayCommand(() => GyroSmoothingWindowMs = 50);

        private RelayCommand _resetGyroAccelerationCommand;
        public RelayCommand ResetGyroAccelerationCommand =>
            _resetGyroAccelerationCommand ??= new RelayCommand(() => GyroAcceleration = 0);

        private RelayCommand _resetGyroOutputCurveCommand;
        public RelayCommand ResetGyroOutputCurveCommand =>
            _resetGyroOutputCurveCommand ??= new RelayCommand(() => GyroOutputCurve = "Linear");

        private RelayCommand _resetGyroEasyAimStickThresholdCommand;
        public RelayCommand ResetGyroEasyAimStickThresholdCommand =>
            _resetGyroEasyAimStickThresholdCommand ??= new RelayCommand(() => GyroEasyAimStickThreshold = 0);

        // The five lists with a Record button beside them.
        void Common.IRecordedInputs.EndRecording(string picker)
        {
            switch (picker)
            {
                case nameof(GyroAimEngageSelectedInput) when GyroAimEngageRecording: FireGyroAimEngageRecord(); break;
                case nameof(LeftTriggerRouteActivatorSelectedInput) when LeftTriggerRouteActivatorRecording: FireLeftTriggerRouteActivatorRecord(); break;
                case nameof(RightTriggerRouteActivatorSelectedInput) when RightTriggerRouteActivatorRecording: FireRightTriggerRouteActivatorRecord(); break;
                case nameof(MouseGestureCustomEngageSelectedInput) when MouseGestureCustomEngageRecording: FireMouseGestureCustomEngageRecord(); break;
                case nameof(MirrorEngageSelectedInput) when MirrorEngageRecording: FireMirrorEngageRecord(); break;
            }
        }

        private RelayCommand _resetGyroAimEngageButtonCommand;
        public RelayCommand ResetGyroAimEngageButtonCommand =>
            _resetGyroAimEngageButtonCommand ??= new RelayCommand(() =>
            {
                if (GyroAimEngageRecording) FireGyroAimEngageRecord();
                GyroAimEngageButton = "";
                GyroAimEngageDeviceGuid = "";
            });

        private RelayCommand _resetGyroAimEngageModeCommand;
        public RelayCommand ResetGyroAimEngageModeCommand =>
            _resetGyroAimEngageModeCommand ??= new RelayCommand(() => GyroAimEngageMode = "Hold");

        private RelayCommand _resetGyroEngageStickSideCommand;
        public RelayCommand ResetGyroEngageStickSideCommand =>
            _resetGyroEngageStickSideCommand ??= new RelayCommand(() => GyroEngageStickSide = "Right");

        private RelayCommand _resetGyroEngageStickDirectionCommand;
        public RelayCommand ResetGyroEngageStickDirectionCommand =>
            _resetGyroEngageStickDirectionCommand ??= new RelayCommand(() => GyroEngageStickDirection = "Full");

        /// <summary>Whether the Aim Engage recorder is currently
        /// listening for the next physical input. Drives the record
        /// button's icon + tooltip swap so the affordance matches the
        /// mapping-table convention (Stop glyph + "Recording…" tooltip
        /// while active, Record glyph + "Record" tooltip while idle).</summary>
        private bool _gyroAimEngageRecording;
        public bool GyroAimEngageRecording
        {
            get => _gyroAimEngageRecording;
            set
            {
                if (SetProperty(ref _gyroAimEngageRecording, value))
                {
                    OnPropertyChanged(nameof(GyroAimEngageRecordButtonIcon));
                    OnPropertyChanged(nameof(GyroAimEngageRecordButtonText));
                }
            }
        }
        /// <summary>Segoe MDL2 glyph for the record button — Stop while
        /// recording, Record while idle. Mirrors
        /// <see cref="MappingItem.RecordButtonIcon"/>.</summary>
        // Note: the property below uses  (Stop) and  (Record)
        // via the implicit literal — keep the body single-line so future
        // edits don't desync the glyphs.
        public string GyroAimEngageRecordButtonIcon => _gyroAimEngageRecording ? "" : "";
        /// <summary>Localized tooltip for the record button. Mirrors
        /// <see cref="MappingItem.RecordButtonText"/>.</summary>
        public string GyroAimEngageRecordButtonText => _gyroAimEngageRecording
            ? Strings.Instance.Common_Recording
            : Strings.Instance.Common_Record;

        /// <summary>Fires when the user clicks the Record button next to
        /// the Aim Engage picker. MainWindow listens and either starts a
        /// freeform recorder session (if idle) or cancels (if already
        /// recording), matching the mapping-table Toggle pattern.</summary>
        public event EventHandler GyroAimEngageRecordRequested;
        public void FireGyroAimEngageRecord() => GyroAimEngageRecordRequested?.Invoke(this, EventArgs.Empty);

        private RelayCommand _gyroAimEngageRecordCommand;
        public RelayCommand GyroAimEngageRecordCommand =>
            _gyroAimEngageRecordCommand ??= new RelayCommand(FireGyroAimEngageRecord);

        // ─── Per-card Reset All commands. Each clears every field
        //     inside its card to the canonical default — matches the
        //     "Reset All" button next to each card title used in the
        //     Triggers, AT, Lighting, and Force Feedback groups. ───
        /// <summary>The Gyro card's Reset All (the sections pass of #574):
        /// the card's own rows and its More, which are Motion Passthrough and
        /// the sensitivity with its units, inverts and Real-World
        /// Calibration. The calibration is a measurement, which Reset
        /// Calibration alone clears, and each feature line resets its own
        /// settings, the Reference Frame's included.</summary>
        private RelayCommand _resetGyroCardCommand;
        public RelayCommand ResetGyroCardCommand =>
            _resetGyroCardCommand ??= new RelayCommand(() =>
            {
                GyroApplyTuningToPassthrough = false;
                GyroSensitivityH = 1.0;
                GyroSensitivityV = 1.0;
                GyroSensitivityUnits = "Multiplier";
                GyroInvertPitch = false;
                GyroInvertYaw = false;
                GyroInvertRoll = false;
                GyroRealWorldCalibration = 0;
            });

        private RelayCommand _resetGyroResponseCardCommand;
        public RelayCommand ResetGyroResponseCardCommand =>
            _resetGyroResponseCardCommand ??= new RelayCommand(() =>
            {
                GyroDeadZoneDegPerSec = 3.0;
                GyroTighteningThresholdDegPerSec = 3.0;
                GyroSmoothingThresholdDegPerSec = 8.0;
                GyroSmoothingWindowMs = 50;
                GyroAcceleration = 0;
                GyroOutputCurve = "Linear";
            });

        private RelayCommand _resetGyroEngageCardCommand;
        public RelayCommand ResetGyroEngageCardCommand =>
            _resetGyroEngageCardCommand ??= new RelayCommand(() =>
            {
                if (GyroAimEngageRecording) FireGyroAimEngageRecord();
                GyroEasyAimStickThreshold = 0;
                GyroEngageStickSide = "Right";
                GyroEngageStickDirection = "Full";
                GyroAimEngageButton = "";
                GyroAimEngageDeviceGuid = "";
                GyroAimEngageMode = "Hold";
                GyroActivation = "";
                GyroRecenterOnEngage = false;
            });

        // ─────────────────────────────────────────────────────────────
        //  Trigger rumble routing (issue #102). Per-trigger Source / Mode /
        //  Scale plus a cross-device Activator (descriptor + owning device,
        //  the same picker shape as Gyro Aim Engage) and an Activator Mode
        //  (Hold / Toggle / AlwaysOn). Backed by the matching PadSetting
        //  fields, synced in LoadPadSettingToViewModel / SavePadSetting.
        // ─────────────────────────────────────────────────────────────

        // ─── Left trigger ───
        private string _leftTriggerRouteSource = "None";
        public string LeftTriggerRouteSource
        {
            get => _leftTriggerRouteSource;
            set
            {
                if (SetProperty(ref _leftTriggerRouteSource, string.IsNullOrEmpty(value) ? "None" : value))
                    OnPropertyChanged(nameof(IsTriggerRoutingOn));
            }
        }

        /// <summary>Whether either trigger's rumble is routed from a source,
        /// for the fold's summary. The two sources are names ("None",
        /// "MainLeft" and so on), which a summary cannot read as on or
        /// off.</summary>
        public bool IsTriggerRoutingOn => _leftTriggerRouteSource != "None" || _rightTriggerRouteSource != "None";

        private string _leftTriggerRouteMode = "Duplicate";
        public string LeftTriggerRouteMode
        {
            get => _leftTriggerRouteMode;
            set => SetProperty(ref _leftTriggerRouteMode, string.IsNullOrEmpty(value) ? "Duplicate" : value);
        }

        private int _leftTriggerRouteScale = 100;
        public int LeftTriggerRouteScale
        {
            get => _leftTriggerRouteScale;
            set => SetProperty(ref _leftTriggerRouteScale, Math.Clamp(value, 0, 200));
        }

        private string _leftTriggerRouteActivator = "";
        public string LeftTriggerRouteActivator
        {
            get => _leftTriggerRouteActivator;
            set { if (SetProperty(ref _leftTriggerRouteActivator, value ?? "")) OnPropertyChanged(nameof(LeftTriggerRouteActivatorSelectedInput)); }
        }

        private string _leftTriggerRouteActivatorDeviceGuid = "";
        public string LeftTriggerRouteActivatorDeviceGuid
        {
            get => _leftTriggerRouteActivatorDeviceGuid;
            set { if (SetProperty(ref _leftTriggerRouteActivatorDeviceGuid, value ?? "")) OnPropertyChanged(nameof(LeftTriggerRouteActivatorSelectedInput)); }
        }

        private string _leftTriggerRouteActivatorMode = "Hold";
        public string LeftTriggerRouteActivatorMode
        {
            get => _leftTriggerRouteActivatorMode;
            set => SetProperty(ref _leftTriggerRouteActivatorMode, string.IsNullOrEmpty(value) ? "Hold" : value);
        }

        /// <summary>InputChoice projection over the left-trigger activator
        /// descriptor + device GUID, mirroring <see cref="GyroAimEngageSelectedInput"/>.
        /// A null write-back from the ComboBox's TwoWay binding is ignored so a
        /// transient empty list (during device switch) doesn't wipe the binding.</summary>
        public InputChoice LeftTriggerRouteActivatorSelectedInput
        {
            get
            {
                if (string.IsNullOrEmpty(_leftTriggerRouteActivator)) return null;
                return PadForge.Common.MappingDisplayResolver.FindChoiceOnDevice(
                    SlotAvailableInputs, _leftTriggerRouteActivator, _leftTriggerRouteActivatorDeviceGuid);
            }
            set
            {
                if (value == null) return;
                if (LeftTriggerRouteActivatorRecording) FireLeftTriggerRouteActivatorRecord();
                LeftTriggerRouteActivator = PadForge.Common.Input.InputManager.PressPick(value.Descriptor, value.DeviceGuid);
                LeftTriggerRouteActivatorDeviceGuid = value.DeviceGuid ?? "";
            }
        }
        public void OnLeftTriggerRouteActivatorSelectedInputRefresh()
            => OnPropertyChanged(nameof(LeftTriggerRouteActivatorSelectedInput));

        private bool _leftTriggerRouteActivatorRecording;
        public bool LeftTriggerRouteActivatorRecording
        {
            get => _leftTriggerRouteActivatorRecording;
            set
            {
                if (SetProperty(ref _leftTriggerRouteActivatorRecording, value))
                {
                    OnPropertyChanged(nameof(LeftTriggerRouteActivatorRecordButtonIcon));
                    OnPropertyChanged(nameof(LeftTriggerRouteActivatorRecordButtonText));
                }
            }
        }
        // Segoe MDL2 glyphs:  Stop (recording),  Record (idle).
        public string LeftTriggerRouteActivatorRecordButtonIcon => _leftTriggerRouteActivatorRecording ? "" : "";
        public string LeftTriggerRouteActivatorRecordButtonText => _leftTriggerRouteActivatorRecording
            ? Strings.Instance.Common_Recording
            : Strings.Instance.Common_Record;
        public event EventHandler LeftTriggerRouteActivatorRecordRequested;
        public void FireLeftTriggerRouteActivatorRecord() => LeftTriggerRouteActivatorRecordRequested?.Invoke(this, EventArgs.Empty);
        private RelayCommand _leftTriggerRouteActivatorRecordCommand;
        public RelayCommand LeftTriggerRouteActivatorRecordCommand =>
            _leftTriggerRouteActivatorRecordCommand ??= new RelayCommand(FireLeftTriggerRouteActivatorRecord);

        private RelayCommand _resetLeftTriggerRouteActivatorCommand;
        public RelayCommand ResetLeftTriggerRouteActivatorCommand =>
            _resetLeftTriggerRouteActivatorCommand ??= new RelayCommand(() =>
            {
                if (LeftTriggerRouteActivatorRecording) FireLeftTriggerRouteActivatorRecord();
                LeftTriggerRouteActivator = "";
                LeftTriggerRouteActivatorDeviceGuid = "";
            });

        // ─── Right trigger ───
        private string _rightTriggerRouteSource = "None";
        public string RightTriggerRouteSource
        {
            get => _rightTriggerRouteSource;
            set
            {
                if (SetProperty(ref _rightTriggerRouteSource, string.IsNullOrEmpty(value) ? "None" : value))
                    OnPropertyChanged(nameof(IsTriggerRoutingOn));
            }
        }

        private string _rightTriggerRouteMode = "Duplicate";
        public string RightTriggerRouteMode
        {
            get => _rightTriggerRouteMode;
            set => SetProperty(ref _rightTriggerRouteMode, string.IsNullOrEmpty(value) ? "Duplicate" : value);
        }

        private int _rightTriggerRouteScale = 100;
        public int RightTriggerRouteScale
        {
            get => _rightTriggerRouteScale;
            set => SetProperty(ref _rightTriggerRouteScale, Math.Clamp(value, 0, 200));
        }

        private string _rightTriggerRouteActivator = "";
        public string RightTriggerRouteActivator
        {
            get => _rightTriggerRouteActivator;
            set { if (SetProperty(ref _rightTriggerRouteActivator, value ?? "")) OnPropertyChanged(nameof(RightTriggerRouteActivatorSelectedInput)); }
        }

        private string _rightTriggerRouteActivatorDeviceGuid = "";
        public string RightTriggerRouteActivatorDeviceGuid
        {
            get => _rightTriggerRouteActivatorDeviceGuid;
            set { if (SetProperty(ref _rightTriggerRouteActivatorDeviceGuid, value ?? "")) OnPropertyChanged(nameof(RightTriggerRouteActivatorSelectedInput)); }
        }

        private string _rightTriggerRouteActivatorMode = "Hold";
        public string RightTriggerRouteActivatorMode
        {
            get => _rightTriggerRouteActivatorMode;
            set => SetProperty(ref _rightTriggerRouteActivatorMode, string.IsNullOrEmpty(value) ? "Hold" : value);
        }

        /// <summary>InputChoice projection over the right-trigger activator
        /// descriptor + device GUID. See <see cref="LeftTriggerRouteActivatorSelectedInput"/>.</summary>
        public InputChoice RightTriggerRouteActivatorSelectedInput
        {
            get
            {
                if (string.IsNullOrEmpty(_rightTriggerRouteActivator)) return null;
                return PadForge.Common.MappingDisplayResolver.FindChoiceOnDevice(
                    SlotAvailableInputs, _rightTriggerRouteActivator, _rightTriggerRouteActivatorDeviceGuid);
            }
            set
            {
                if (value == null) return;
                if (RightTriggerRouteActivatorRecording) FireRightTriggerRouteActivatorRecord();
                RightTriggerRouteActivator = PadForge.Common.Input.InputManager.PressPick(value.Descriptor, value.DeviceGuid);
                RightTriggerRouteActivatorDeviceGuid = value.DeviceGuid ?? "";
            }
        }
        public void OnRightTriggerRouteActivatorSelectedInputRefresh()
            => OnPropertyChanged(nameof(RightTriggerRouteActivatorSelectedInput));

        private bool _rightTriggerRouteActivatorRecording;
        public bool RightTriggerRouteActivatorRecording
        {
            get => _rightTriggerRouteActivatorRecording;
            set
            {
                if (SetProperty(ref _rightTriggerRouteActivatorRecording, value))
                {
                    OnPropertyChanged(nameof(RightTriggerRouteActivatorRecordButtonIcon));
                    OnPropertyChanged(nameof(RightTriggerRouteActivatorRecordButtonText));
                }
            }
        }
        public string RightTriggerRouteActivatorRecordButtonIcon => _rightTriggerRouteActivatorRecording ? "" : "";
        public string RightTriggerRouteActivatorRecordButtonText => _rightTriggerRouteActivatorRecording
            ? Strings.Instance.Common_Recording
            : Strings.Instance.Common_Record;
        public event EventHandler RightTriggerRouteActivatorRecordRequested;
        public void FireRightTriggerRouteActivatorRecord() => RightTriggerRouteActivatorRecordRequested?.Invoke(this, EventArgs.Empty);
        private RelayCommand _rightTriggerRouteActivatorRecordCommand;
        public RelayCommand RightTriggerRouteActivatorRecordCommand =>
            _rightTriggerRouteActivatorRecordCommand ??= new RelayCommand(FireRightTriggerRouteActivatorRecord);

        private RelayCommand _resetRightTriggerRouteActivatorCommand;
        public RelayCommand ResetRightTriggerRouteActivatorCommand =>
            _resetRightTriggerRouteActivatorCommand ??= new RelayCommand(() =>
            {
                if (RightTriggerRouteActivatorRecording) FireRightTriggerRouteActivatorRecord();
                RightTriggerRouteActivator = "";
                RightTriggerRouteActivatorDeviceGuid = "";
            });

        /// <summary>Resets the whole Trigger Routing card to defaults (#102).</summary>
        private RelayCommand _resetTriggerRouteCardCommand;
        public RelayCommand ResetTriggerRouteCardCommand =>
            _resetTriggerRouteCardCommand ??= new RelayCommand(() =>
            {
                if (LeftTriggerRouteActivatorRecording) FireLeftTriggerRouteActivatorRecord();
                if (RightTriggerRouteActivatorRecording) FireRightTriggerRouteActivatorRecord();
                LeftTriggerRouteSource = "None";
                LeftTriggerRouteMode = "Duplicate";
                LeftTriggerRouteScale = 100;
                LeftTriggerRouteActivator = "";
                LeftTriggerRouteActivatorDeviceGuid = "";
                LeftTriggerRouteActivatorMode = "Hold";
                RightTriggerRouteSource = "None";
                RightTriggerRouteMode = "Duplicate";
                RightTriggerRouteScale = 100;
                RightTriggerRouteActivator = "";
                RightTriggerRouteActivatorDeviceGuid = "";
                RightTriggerRouteActivatorMode = "Hold";
            });

        // Per-option resets for the Trigger Routing card (#102).
        private RelayCommand _resetLeftTriggerRouteSourceCommand;
        public RelayCommand ResetLeftTriggerRouteSourceCommand =>
            _resetLeftTriggerRouteSourceCommand ??= new RelayCommand(() => LeftTriggerRouteSource = "None");
        private RelayCommand _resetLeftTriggerRouteModeCommand;
        public RelayCommand ResetLeftTriggerRouteModeCommand =>
            _resetLeftTriggerRouteModeCommand ??= new RelayCommand(() => LeftTriggerRouteMode = "Duplicate");
        private RelayCommand _resetLeftTriggerRouteScaleCommand;
        public RelayCommand ResetLeftTriggerRouteScaleCommand =>
            _resetLeftTriggerRouteScaleCommand ??= new RelayCommand(() => LeftTriggerRouteScale = 100);
        private RelayCommand _resetLeftTriggerRouteActivatorModeCommand;
        public RelayCommand ResetLeftTriggerRouteActivatorModeCommand =>
            _resetLeftTriggerRouteActivatorModeCommand ??= new RelayCommand(() => LeftTriggerRouteActivatorMode = "Hold");

        private RelayCommand _resetRightTriggerRouteSourceCommand;
        public RelayCommand ResetRightTriggerRouteSourceCommand =>
            _resetRightTriggerRouteSourceCommand ??= new RelayCommand(() => RightTriggerRouteSource = "None");
        private RelayCommand _resetRightTriggerRouteModeCommand;
        public RelayCommand ResetRightTriggerRouteModeCommand =>
            _resetRightTriggerRouteModeCommand ??= new RelayCommand(() => RightTriggerRouteMode = "Duplicate");
        private RelayCommand _resetRightTriggerRouteScaleCommand;
        public RelayCommand ResetRightTriggerRouteScaleCommand =>
            _resetRightTriggerRouteScaleCommand ??= new RelayCommand(() => RightTriggerRouteScale = 100);
        private RelayCommand _resetRightTriggerRouteActivatorModeCommand;
        public RelayCommand ResetRightTriggerRouteActivatorModeCommand =>
            _resetRightTriggerRouteActivatorModeCommand ??= new RelayCommand(() => RightTriggerRouteActivatorMode = "Hold");

        private int _forceOverallGain = 100;
        public int ForceOverallGain { get => _forceOverallGain; set => SetProperty(ref _forceOverallGain, Math.Clamp(value, 0, 100)); }

        private int _leftMotorStrength = 100;
        public int LeftMotorStrength { get => _leftMotorStrength; set => SetProperty(ref _leftMotorStrength, Math.Clamp(value, 0, 100)); }

        private int _rightMotorStrength = 100;
        public int RightMotorStrength { get => _rightMotorStrength; set => SetProperty(ref _rightMotorStrength, Math.Clamp(value, 0, 100)); }

        private bool _swapMotors;
        public bool SwapMotors { get => _swapMotors; set => SetProperty(ref _swapMotors, value); }

        private bool _triggerRumbleFold;
        /// <summary>Fold the game's trigger-motor channels into the body
        /// motors on devices without trigger motors (#271 item 2).</summary>
        public bool TriggerRumbleFold { get => _triggerRumbleFold; set => SetProperty(ref _triggerRumbleFold, value); }

        private int _wheelRotationRange = 900;
        /// <summary>Native-FFB wheel hardware rotation range in degrees, within
        /// the loaded wheel's range (<see cref="WheelRangeMinimum"/>,
        /// <see cref="WheelRangeMaximum"/>). Persisted in PadSetting.RotationRange;
        /// applied via the vendor HID writer in Step 2.</summary>
        public int WheelRotationRange
        {
            get => _wheelRotationRange;
            set => SetProperty(ref _wheelRotationRange, Math.Clamp(value, _wheelRangeMinimum, _wheelRangeMaximum));
        }

        private bool _wheelRotationRangeEnabled = true;
        /// <summary>Whether PadForge sends <see cref="WheelRotationRange"/> to the
        /// wheel. Off leaves the range to the wheel and its own software, and
        /// PadForge sends none (discussion #512). Persisted in
        /// PadSetting.RotationRangeEnabled.</summary>
        public bool WheelRotationRangeEnabled { get => _wheelRotationRangeEnabled; set => SetProperty(ref _wheelRotationRangeEnabled, value); }

        private int _wheelRangeMinimum = Common.Input.WheelRangeLimits.AnyMin;
        private int _wheelRangeMaximum = Common.Input.WheelRangeLimits.AnyMax;

        /// <summary>The least range the loaded wheel takes, which bounds the
        /// slider and <see cref="WheelRotationRange"/> (discussion #512: a
        /// TS-PC set to 40° was sent 140° behind a slider that offered 40°).</summary>
        public int WheelRangeMinimum { get => _wheelRangeMinimum; private set => SetProperty(ref _wheelRangeMinimum, value); }

        /// <summary>The greatest range the loaded wheel takes.</summary>
        public int WheelRangeMaximum { get => _wheelRangeMaximum; private set => SetProperty(ref _wheelRangeMaximum, value); }

        /// <summary>Loads a device's stored range with the bounds of that
        /// device's wheel (<see cref="Common.Input.WheelRangeLimits"/>), or
        /// the widest any writer takes when no native writer drives it. A
        /// stored range outside the bounds loads as the bound, the range the
        /// wheel gets. The bounds change only here, with the values of the
        /// device they belong to: a device switch saves the outgoing device's
        /// values before the incoming device loads, and bounds changed
        /// between the two would clamp the outgoing device's range by the
        /// incoming wheel and save it that way.</summary>
        public void LoadWheelRotationRange(int degrees, (int Min, int Max)? limits)
        {
            var (min, max) = limits ?? (Common.Input.WheelRangeLimits.AnyMin, Common.Input.WheelRangeLimits.AnyMax);
            if (min > max) (min, max) = (max, min);
            // Ordered so the slider's Minimum never passes its Maximum.
            if (min > _wheelRangeMaximum)
            {
                WheelRangeMaximum = max;
                WheelRangeMinimum = min;
            }
            else
            {
                WheelRangeMinimum = min;
                WheelRangeMaximum = max;
            }
            WheelRotationRange = degrees;
        }

        private int _wheelAutoCenter;
        /// <summary>Auto Centering Strength, the Centering card's Spring mode
        /// (0 to 100%, 0 is off). Persisted in
        /// PadSetting.AutoCenterStrength.</summary>
        public int WheelAutoCenter { get => _wheelAutoCenter; set => SetProperty(ref _wheelAutoCenter, Math.Clamp(value, 0, 100)); }

        private bool _wheelRpmLeds;
        /// <summary>Drive the wheel's RPM / shift LEDs from game telemetry (Logitech /
        /// Fanatec). Persisted in PadSetting.WheelRpmLeds; consumed by Step 2.</summary>
        public bool WheelRpmLeds { get => _wheelRpmLeds; set => SetProperty(ref _wheelRpmLeds, value); }

        private RelayCommand _resetWheelRotationRangeCommand;
        public RelayCommand ResetWheelRotationRangeCommand =>
            _resetWheelRotationRangeCommand ??= new RelayCommand(() => WheelRotationRange = 900);

        private RelayCommand _resetWheelAutoCenterCommand;
        public RelayCommand ResetWheelAutoCenterCommand =>
            _resetWheelAutoCenterCommand ??= new RelayCommand(() => WheelAutoCenter = 0);

        private RelayCommand _resetWheelRpmLedsCommand;
        public RelayCommand ResetWheelRpmLedsCommand =>
            _resetWheelRpmLedsCommand ??= new RelayCommand(() => WheelRpmLeds = false);

        private RelayCommand _resetWheelAllCommand;
        public RelayCommand ResetWheelAllCommand =>
            _resetWheelAllCommand ??= new RelayCommand(() =>
            {
                WheelRotationRange = 900;
                WheelRotationRangeEnabled = true;
                WheelRpmLeds = false;
            });

        // ─── Novint Falcon (#521), persisted in the PadSetting Falcon* fields ───

        private int _falconFeel;
        /// <summary>0 Joystick, 1 Aim (<see cref="Common.Input.Falcon.FalconFeel"/>).</summary>
        public int FalconFeel
        {
            get => _falconFeel;
            set
            {
                if (!SetProperty(ref _falconFeel, Math.Clamp(value, 0, 1))) return;
                OnPropertyChanged(nameof(FalconIsJoystick));
                OnPropertyChanged(nameof(FalconIsAim));
            }
        }

        /// <summary>The Spring row shows for the Joystick feel, and the Brace
        /// and Preload rows for the Aim feel, the feels that read them.</summary>
        public bool FalconIsJoystick => _falconFeel == 0;
        public bool FalconIsAim => _falconFeel == 1;

        private int _falconSpring = 100;
        /// <summary>The Joystick feel's spring, percent of 3 N.</summary>
        public int FalconSpring { get => _falconSpring; set => SetProperty(ref _falconSpring, Math.Clamp(value, 0, 200)); }

        private int _falconKickButton = 1;
        /// <summary>The Kick button, 1 to 4, 0 for none.</summary>
        public int FalconKickButton { get => _falconKickButton; set => SetProperty(ref _falconKickButton, Math.Clamp(value, 0, 4)); }

        private int _falconKick = 100;
        public int FalconKick { get => _falconKick; set => SetProperty(ref _falconKick, Math.Clamp(value, 0, 200)); }

        private int _falconShake = 100;
        public int FalconShake { get => _falconShake; set => SetProperty(ref _falconShake, Math.Clamp(value, 0, 200)); }

        private int _falconBraceButton;
        /// <summary>The Aim feel's Brace button, 1 to 4, 0 for none.</summary>
        public int FalconBraceButton { get => _falconBraceButton; set => SetProperty(ref _falconBraceButton, Math.Clamp(value, 0, 4)); }

        private int _falconPreloadButton;
        /// <summary>The Aim feel's Preload button, 1 to 4, 0 for none.</summary>
        public int FalconPreloadButton { get => _falconPreloadButton; set => SetProperty(ref _falconPreloadButton, Math.Clamp(value, 0, 4)); }

        private int _falconGravity = 100;
        /// <summary>Gravity compensation, percent of standard gravity.</summary>
        public int FalconGravity { get => _falconGravity; set => SetProperty(ref _falconGravity, Math.Clamp(value, 0, 200)); }

        private int _falconForceCap = 8;
        /// <summary>The force cap in newtons.</summary>
        public int FalconForceCap { get => _falconForceCap; set => SetProperty(ref _falconForceCap, Math.Clamp(value, 1, 8)); }

        private RelayCommand _resetFalconSpringCommand, _resetFalconKickCommand, _resetFalconShakeCommand,
            _resetFalconGravityCommand, _resetFalconForceCapCommand, _resetFalconAllCommand;
        public RelayCommand ResetFalconSpringCommand => _resetFalconSpringCommand ??= new RelayCommand(() => FalconSpring = 100);
        public RelayCommand ResetFalconKickCommand => _resetFalconKickCommand ??= new RelayCommand(() => FalconKick = 100);
        public RelayCommand ResetFalconShakeCommand => _resetFalconShakeCommand ??= new RelayCommand(() => FalconShake = 100);
        public RelayCommand ResetFalconGravityCommand => _resetFalconGravityCommand ??= new RelayCommand(() => FalconGravity = 100);
        public RelayCommand ResetFalconForceCapCommand => _resetFalconForceCapCommand ??= new RelayCommand(() => FalconForceCap = 8);
        public RelayCommand ResetFalconAllCommand =>
            _resetFalconAllCommand ??= new RelayCommand(() =>
            {
                FalconFeel = 0;
                FalconSpring = 100;
                FalconKickButton = 1;
                FalconKick = 100;
                FalconShake = 100;
                FalconBraceButton = 0;
                FalconPreloadButton = 0;
                FalconGravity = 100;
                FalconForceCap = 8;
            });

        private ICommand _resetForceAllCommand;
        public ICommand ResetForceAllCommand => _resetForceAllCommand ??= new RelayCommand(() =>
        {
            ForceOverallGain = 100;
            ResetSteeringAngleRumble();
            LeftMotorStrength = 100;
            RightMotorStrength = 100;
            SwapMotors = false;
            TriggerRumbleFold = false;
            DeviceConfig.ResetSteadyGripRumbleCommand.Execute(null);
            AudioRumbleEnabled = false;
            AudioRumbleSensitivity = 4.0;
            AudioRumbleCutoffHz = 80.0;
            AudioRumbleLeftMotor = 100;
            AudioRumbleRightMotor = 100;
            ConstantForceEnabled = false;
            ConstantForceX = 0;
            ConstantForceY = 0;
        });

        // ── Impulse Triggers (Xbox One+ per-trigger motors) ──
        // Gated on at least one assigned device exposing
        // SDL_PROP_JOYSTICK_CAP_TRIGGER_RUMBLE_BOOLEAN. Settings round-trip
        // through PadSetting.ImpulseLeftStrength / ImpulseRightStrength /
        // ImpulseSwapTriggers. Meter bars feed from
        // SelectedDeviceVibrationStates (trigger-motor fields populated by
        // ComputeFinalVibrationStates).

        private int _impulseOverallGain = 100;
        public int ImpulseOverallGain { get => _impulseOverallGain; set => SetProperty(ref _impulseOverallGain, Math.Clamp(value, 0, 100)); }

        private int _impulseLeftStrength = 100;
        public int ImpulseLeftStrength { get => _impulseLeftStrength; set => SetProperty(ref _impulseLeftStrength, Math.Clamp(value, 0, 100)); }

        private int _impulseRightStrength = 100;
        public int ImpulseRightStrength { get => _impulseRightStrength; set => SetProperty(ref _impulseRightStrength, Math.Clamp(value, 0, 100)); }

        private bool _impulseSwapTriggers;
        public bool ImpulseSwapTriggers { get => _impulseSwapTriggers; set => SetProperty(ref _impulseSwapTriggers, value); }

        private bool _atVibrationToImpulse;
        /// <summary>Selective adaptive-trigger translation (#271 item 3):
        /// vibration-class DS5 trigger programs rendered on the impulse
        /// motors; resistance-class programs deliberately ignored.</summary>
        public bool AtVibrationToImpulse { get => _atVibrationToImpulse; set => SetProperty(ref _atVibrationToImpulse, value); }

        // ── Game mods (#529): what a DSX game mod sets on this slot, on the
        //    group it sets it on. Never saved: InputService fills them from
        //    what the mods hold, and empty hides each.
        private string _gameModTriggersLine = string.Empty;
        /// <summary>The Adaptive Triggers group's line while a mod holds a
        /// trigger program here.</summary>
        public string GameModTriggersLine { get => _gameModTriggersLine; set => SetProperty(ref _gameModTriggersLine, value ?? string.Empty); }

        private string _gameModImpulseLine = string.Empty;
        /// <summary>The Impulse Triggers group's line for the same programs,
        /// which Translate Adaptive Trigger Vibrations plays there.</summary>
        public string GameModImpulseLine { get => _gameModImpulseLine; set => SetProperty(ref _gameModImpulseLine, value ?? string.Empty); }

        private string _gameModLightsLine = string.Empty;
        /// <summary>The Lighting group's line while a mod holds a light here.</summary>
        public string GameModLightsLine { get => _gameModLightsLine; set => SetProperty(ref _gameModLightsLine, value ?? string.Empty); }

        // ── Constant Trigger Force (Xbox One+ trigger-motor analogue of
        //    Constant Force). Two independent 0..1 magnitudes that the
        //    Engine ConstantTriggerForceEvaluator applies when game/macro
        //    trigger rumble is silent and the enable flag is on.
        private bool _constantTriggerForceEnabled;
        public bool ConstantTriggerForceEnabled
        {
            get => _constantTriggerForceEnabled;
            set => SetProperty(ref _constantTriggerForceEnabled, value);
        }

        private double _constantTriggerForceLeft;
        public double ConstantTriggerForceLeft
        {
            get => _constantTriggerForceLeft;
            set => SetProperty(ref _constantTriggerForceLeft, Math.Clamp(value, 0.0, 1.0));
        }

        private double _constantTriggerForceRight;
        public double ConstantTriggerForceRight
        {
            get => _constantTriggerForceRight;
            set => SetProperty(ref _constantTriggerForceRight, Math.Clamp(value, 0.0, 1.0));
        }

        // ── Audio Trigger Rumble (Xbox One+ trigger-motor analogue of
        //    Audio Bass Rumble). Shares the slot's
        //    AudioBassDetector but uses its own parallel filter chain
        //    with independent Sensitivity / CutoffHz. Per-trigger
        //    scales also independent.
        private bool _audioRumbleTriggersEnabled;
        public bool AudioRumbleTriggersEnabled
        {
            get => _audioRumbleTriggersEnabled;
            set => SetProperty(ref _audioRumbleTriggersEnabled, value);
        }

        private double _audioRumbleTriggersSensitivity = 4.0;
        public double AudioRumbleTriggersSensitivity
        {
            get => _audioRumbleTriggersSensitivity;
            set => SetProperty(ref _audioRumbleTriggersSensitivity,
                Math.Clamp(value, AudioBassDetector.MinSensitivity, AudioBassDetector.MaxSensitivity));
        }

        private double _audioRumbleTriggersCutoffHz = 80.0;
        public double AudioRumbleTriggersCutoffHz
        {
            get => _audioRumbleTriggersCutoffHz;
            set => SetProperty(ref _audioRumbleTriggersCutoffHz,
                Math.Clamp(value, AudioBassDetector.MinCutoffHz, AudioBassDetector.MaxCutoffHz));
        }

        private int _audioRumbleLeftTrigger = 100;
        public int AudioRumbleLeftTrigger
        {
            get => _audioRumbleLeftTrigger;
            set => SetProperty(ref _audioRumbleLeftTrigger, Math.Clamp(value, 0, 100));
        }

        private int _audioRumbleRightTrigger = 100;
        public int AudioRumbleRightTrigger
        {
            get => _audioRumbleRightTrigger;
            set => SetProperty(ref _audioRumbleRightTrigger, Math.Clamp(value, 0, 100));
        }

        private double _audioRumbleTriggersLevelMeter;
        public double AudioRumbleTriggersLevelMeter
        {
            get => _audioRumbleTriggersLevelMeter;
            set => SetProperty(ref _audioRumbleTriggersLevelMeter, value);
        }

        private double _deviceLeftTriggerMotorDisplay;
        public double DeviceLeftTriggerMotorDisplay { get => _deviceLeftTriggerMotorDisplay; set => SetProperty(ref _deviceLeftTriggerMotorDisplay, value); }

        private double _deviceRightTriggerMotorDisplay;
        public double DeviceRightTriggerMotorDisplay { get => _deviceRightTriggerMotorDisplay; set => SetProperty(ref _deviceRightTriggerMotorDisplay, value); }

        private ICommand _resetImpulseAllCommand;
        public ICommand ResetImpulseAllCommand => _resetImpulseAllCommand ??= new RelayCommand(() =>
        {
            ImpulseOverallGain = 100;
            ImpulseLeftStrength = 100;
            ImpulseRightStrength = 100;
            ImpulseSwapTriggers = false;
            AtVibrationToImpulse = false;
            ConstantTriggerForceEnabled = false;
            ConstantTriggerForceLeft = 0;
            ConstantTriggerForceRight = 0;
            AudioRumbleTriggersEnabled = false;
            AudioRumbleTriggersSensitivity = 4.0;
            AudioRumbleTriggersCutoffHz = 80.0;
            AudioRumbleLeftTrigger = 100;
            AudioRumbleRightTrigger = 100;
        });

        private ICommand _resetImpulseOverallGainCommand;
        public ICommand ResetImpulseOverallGainCommand => _resetImpulseOverallGainCommand ??= new RelayCommand(() => ImpulseOverallGain = 100);
        private ICommand _resetImpulseLeftCommand;
        public ICommand ResetImpulseLeftCommand => _resetImpulseLeftCommand ??= new RelayCommand(() => ImpulseLeftStrength = 100);
        private ICommand _resetImpulseRightCommand;
        public ICommand ResetImpulseRightCommand => _resetImpulseRightCommand ??= new RelayCommand(() => ImpulseRightStrength = 100);

        // ── Constant Trigger Force reset commands ──
        private ICommand _resetConstantTriggerLeftCommand;
        public ICommand ResetConstantTriggerLeftCommand => _resetConstantTriggerLeftCommand ??= new RelayCommand(() => ConstantTriggerForceLeft = 0);
        private ICommand _resetConstantTriggerRightCommand;
        public ICommand ResetConstantTriggerRightCommand => _resetConstantTriggerRightCommand ??= new RelayCommand(() => ConstantTriggerForceRight = 0);

        // ── Audio Trigger Rumble reset commands ──
        private ICommand _resetAudioTriggerRumbleAllCommand;
        public ICommand ResetAudioTriggerRumbleAllCommand => _resetAudioTriggerRumbleAllCommand ??= new RelayCommand(() =>
        {
            AudioRumbleTriggersEnabled = false;
            AudioRumbleTriggersSensitivity = 4.0;
            AudioRumbleTriggersCutoffHz = 80.0;
            AudioRumbleLeftTrigger = 100;
            AudioRumbleRightTrigger = 100;
        });

        private ICommand _resetAudioTriggerSensitivityCommand;
        public ICommand ResetAudioTriggerSensitivityCommand => _resetAudioTriggerSensitivityCommand ??= new RelayCommand(() => AudioRumbleTriggersSensitivity = 4.0);
        private ICommand _resetAudioTriggerCutoffCommand;
        public ICommand ResetAudioTriggerCutoffCommand => _resetAudioTriggerCutoffCommand ??= new RelayCommand(() => AudioRumbleTriggersCutoffHz = 80.0);
        private ICommand _resetAudioLeftTriggerCommand;
        public ICommand ResetAudioLeftTriggerCommand => _resetAudioLeftTriggerCommand ??= new RelayCommand(() => AudioRumbleLeftTrigger = 100);
        private ICommand _resetAudioRightTriggerCommand;
        public ICommand ResetAudioRightTriggerCommand => _resetAudioRightTriggerCommand ??= new RelayCommand(() => AudioRumbleRightTrigger = 100);

        private ICommand _resetOverallGainCommand;
        public ICommand ResetOverallGainCommand => _resetOverallGainCommand ??= new RelayCommand(() => ForceOverallGain = 100);
        private ICommand _resetLeftMotorCommand;
        public ICommand ResetLeftMotorCommand => _resetLeftMotorCommand ??= new RelayCommand(() => LeftMotorStrength = 100);
        private ICommand _resetRightMotorCommand;
        public ICommand ResetRightMotorCommand => _resetRightMotorCommand ??= new RelayCommand(() => RightMotorStrength = 100);

        private double _rawLeftMotorDisplay;
        /// <summary>The motor command the GAME put on the virtual pad, before
        /// any device's settings. The Force Feedback group's raw bar reads this and its
        /// output bar reads the selected device's scaled value, so the gap
        /// between them is the user's settings. It used to read the slot meter,
        /// which is already past every device's settings, so both bars showed
        /// processed values under different labels.</summary>
        public double RawLeftMotorDisplay { get => _rawLeftMotorDisplay; set => SetProperty(ref _rawLeftMotorDisplay, value); }

        private double _rawRightMotorDisplay;
        public double RawRightMotorDisplay { get => _rawRightMotorDisplay; set => SetProperty(ref _rawRightMotorDisplay, value); }

        private double _deviceLeftMotorDisplay;
        /// <summary>Selected device's own motor activity (its PadSetting's
        /// gain / motor strengths / audio rumble / constant force applied
        /// to the slot's raw vibration). Drives the Force Feedback group motor bar.
        /// That meter MUST be device-specific so users editing one device's
        /// FFB settings see what's effectively reaching THAT device, not
        /// the slot-wide max.</summary>
        public double DeviceLeftMotorDisplay { get => _deviceLeftMotorDisplay; set => SetProperty(ref _deviceLeftMotorDisplay, value); }

        private double _deviceRightMotorDisplay;
        public double DeviceRightMotorDisplay { get => _deviceRightMotorDisplay; set => SetProperty(ref _deviceRightMotorDisplay, value); }

        // ── Audio Bass Rumble (per-device) ──

        private bool _audioRumbleEnabled;
        public bool AudioRumbleEnabled { get => _audioRumbleEnabled; set => SetProperty(ref _audioRumbleEnabled, value); }

        private double _audioRumbleSensitivity = 4.0;
        public double AudioRumbleSensitivity { get => _audioRumbleSensitivity; set => SetProperty(ref _audioRumbleSensitivity, Math.Clamp(value, AudioBassDetector.MinSensitivity, AudioBassDetector.MaxSensitivity)); }

        private double _audioRumbleCutoffHz = 80.0;
        public double AudioRumbleCutoffHz { get => _audioRumbleCutoffHz; set => SetProperty(ref _audioRumbleCutoffHz, Math.Clamp(value, AudioBassDetector.MinCutoffHz, AudioBassDetector.MaxCutoffHz)); }

        private int _audioRumbleLeftMotor = 100;
        public int AudioRumbleLeftMotor { get => _audioRumbleLeftMotor; set => SetProperty(ref _audioRumbleLeftMotor, Math.Clamp(value, 0, 100)); }

        private int _audioRumbleRightMotor = 100;
        public int AudioRumbleRightMotor { get => _audioRumbleRightMotor; set => SetProperty(ref _audioRumbleRightMotor, Math.Clamp(value, 0, 100)); }

        private double _audioRumbleLevelMeter;
        public double AudioRumbleLevelMeter { get => _audioRumbleLevelMeter; set => SetProperty(ref _audioRumbleLevelMeter, value); }

        private ICommand _resetAudioRumbleAllCommand;
        public ICommand ResetAudioRumbleAllCommand => _resetAudioRumbleAllCommand ??= new RelayCommand(() =>
        {
            AudioRumbleEnabled = false;
            AudioRumbleSensitivity = 4.0;
            AudioRumbleCutoffHz = 80.0;
            AudioRumbleLeftMotor = 100;
            AudioRumbleRightMotor = 100;
        });

        private ICommand _resetAudioSensitivityCommand;
        public ICommand ResetAudioSensitivityCommand => _resetAudioSensitivityCommand ??= new RelayCommand(() => AudioRumbleSensitivity = 4.0);
        private ICommand _resetAudioCutoffCommand;
        public ICommand ResetAudioCutoffCommand => _resetAudioCutoffCommand ??= new RelayCommand(() => AudioRumbleCutoffHz = 80.0);
        private ICommand _resetAudioLeftMotorCommand;
        public ICommand ResetAudioLeftMotorCommand => _resetAudioLeftMotorCommand ??= new RelayCommand(() => AudioRumbleLeftMotor = 100);
        private ICommand _resetAudioRightMotorCommand;
        public ICommand ResetAudioRightMotorCommand => _resetAudioRightMotorCommand ??= new RelayCommand(() => AudioRumbleRightMotor = 100);

        // ── Constant Force (per-device) ──
        // PadForge-driven continuous force on the physical device. When
        // enabled, applies until toggled off OR until a game/program
        // emits its own non-zero force; resumes when the game returns
        // to zero. X and Y are normalized [-1, +1]; Y+ is up in the UI
        // grid (engine converts to HID polar internally).

        private bool _constantForceEnabled;
        public bool ConstantForceEnabled { get => _constantForceEnabled; set => SetProperty(ref _constantForceEnabled, value); }

        // ── Steering at-lock feedback (#94), per slot ──
        private bool _steeringAngleRumbleEnabled = false;
        public bool SteeringAngleRumbleEnabled { get => _steeringAngleRumbleEnabled; set => SetProperty(ref _steeringAngleRumbleEnabled, value); }
        private int _steeringAngleRumbleAxis = 0;
        public int SteeringAngleRumbleAxis { get => _steeringAngleRumbleAxis; set => SetProperty(ref _steeringAngleRumbleAxis, Math.Clamp(value, 0, 3)); }
        private int _steeringAngleRumbleStrength = 50;
        public int SteeringAngleRumbleStrength { get => _steeringAngleRumbleStrength; set => SetProperty(ref _steeringAngleRumbleStrength, Math.Clamp(value, 0, 100)); }
        private int _steeringAngleRumbleDeadzone = 2;
        public int SteeringAngleRumbleDeadzone { get => _steeringAngleRumbleDeadzone; set => SetProperty(ref _steeringAngleRumbleDeadzone, Math.Clamp(value, 0, 25)); }
        private int _steeringAngleRumbleMotor = 0;
        /// <summary>0 splits by direction, 1 the left motor, 2 the right (#510). Any other
        /// value reads as 0, as the engine reads it.</summary>
        public int SteeringAngleRumbleMotor { get => _steeringAngleRumbleMotor; set => SetProperty(ref _steeringAngleRumbleMotor, value is >= 0 and <= 2 ? value : 0); }

        private ICommand _resetSteeringAngleRumbleEnabledCommand;
        public ICommand ResetSteeringAngleRumbleEnabledCommand => _resetSteeringAngleRumbleEnabledCommand ??= new RelayCommand(() => SteeringAngleRumbleEnabled = false);
        private ICommand _resetSteeringAngleRumbleAxisCommand;
        public ICommand ResetSteeringAngleRumbleAxisCommand => _resetSteeringAngleRumbleAxisCommand ??= new RelayCommand(() => SteeringAngleRumbleAxis = 0);
        private ICommand _resetSteeringAngleRumbleStrengthCommand;
        public ICommand ResetSteeringAngleRumbleStrengthCommand => _resetSteeringAngleRumbleStrengthCommand ??= new RelayCommand(() => SteeringAngleRumbleStrength = 50);
        private ICommand _resetSteeringAngleRumbleDeadzoneCommand;
        public ICommand ResetSteeringAngleRumbleDeadzoneCommand => _resetSteeringAngleRumbleDeadzoneCommand ??= new RelayCommand(() => SteeringAngleRumbleDeadzone = 2);
        private ICommand _resetSteeringAngleRumbleMotorCommand;
        public ICommand ResetSteeringAngleRumbleMotorCommand => _resetSteeringAngleRumbleMotorCommand ??= new RelayCommand(() => SteeringAngleRumbleMotor = 0);

        private void ResetSteeringAngleRumble()
        {
            SteeringAngleRumbleEnabled = false;
            SteeringAngleRumbleAxis = 0;
            SteeringAngleRumbleStrength = 50;
            SteeringAngleRumbleDeadzone = 2;
            SteeringAngleRumbleMotor = 0;
        }

        private bool _steeringLockRumbleEnabled;
        public bool SteeringLockRumbleEnabled { get => _steeringLockRumbleEnabled; set => SetProperty(ref _steeringLockRumbleEnabled, value); }
        private bool _steeringLockTriggerVibEnabled;
        public bool SteeringLockTriggerVibEnabled { get => _steeringLockTriggerVibEnabled; set => SetProperty(ref _steeringLockTriggerVibEnabled, value); }
        private bool _steeringLockLightbarEnabled;
        public bool SteeringLockLightbarEnabled { get => _steeringLockLightbarEnabled; set => SetProperty(ref _steeringLockLightbarEnabled, value); }
        private bool _steeringLockAtResistanceEnabled;
        public bool SteeringLockATResistanceEnabled { get => _steeringLockAtResistanceEnabled; set => SetProperty(ref _steeringLockAtResistanceEnabled, value); }
        private double _steeringLockPulseMs = 80;
        public double SteeringLockPulseMs { get => _steeringLockPulseMs; set => SetProperty(ref _steeringLockPulseMs, Math.Clamp(value, 0, 2000)); }
        private string _steeringLockLightbarColor = "#FF0000";
        public string SteeringLockLightbarColor
        {
            get => _steeringLockLightbarColor;
            set
            {
                if (SetProperty(ref _steeringLockLightbarColor, NormalizeSteeringLockColor(value)))
                {
                    OnPropertyChanged(nameof(SteeringLockColorR));
                    OnPropertyChanged(nameof(SteeringLockColorG));
                    OnPropertyChanged(nameof(SteeringLockColorB));
                }
            }
        }

        // Canonicalize hex-field input (accepts with/without '#', any case) to "#RRGGBB".
        // Anything unparseable falls back to red, so the picker, sliders, swatch, and hex
        // field stay in sync no matter what the user types.
        private static string NormalizeSteeringLockColor(string value)
        {
            string s = (value ?? "").Trim();
            if (s.StartsWith("#", StringComparison.Ordinal)) s = s.Substring(1);
            if (s.Length == 6
                && byte.TryParse(s.Substring(0, 2), System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture, out byte r)
                && byte.TryParse(s.Substring(2, 2), System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture, out byte g)
                && byte.TryParse(s.Substring(4, 2), System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture, out byte b))
                return FormatSteeringLockColor(r, g, b);
            return "#FF0000";
        }

        // Lightbar pulse color exposed as R/G/B bytes for the shared ColorPickerControl,
        // backed by the persisted hex string above (the engine reads the hex form). Keeps
        // this color setting consistent with every other lightbar color in the app
        // instead of a raw hex text box. Writes funnel back through the hex setter, so the
        // existing dirty/save wiring on SteeringLockLightbarColor still fires.
        public byte SteeringLockColorR { get => ParseSteeringLockColor().r; set { var c = ParseSteeringLockColor(); SteeringLockLightbarColor = FormatSteeringLockColor(value, c.g, c.b); } }
        public byte SteeringLockColorG { get => ParseSteeringLockColor().g; set { var c = ParseSteeringLockColor(); SteeringLockLightbarColor = FormatSteeringLockColor(c.r, value, c.b); } }
        public byte SteeringLockColorB { get => ParseSteeringLockColor().b; set { var c = ParseSteeringLockColor(); SteeringLockLightbarColor = FormatSteeringLockColor(c.r, c.g, value); } }

        private (byte r, byte g, byte b) ParseSteeringLockColor()
        {
            string s = (_steeringLockLightbarColor ?? "#FF0000").Trim();
            if (s.StartsWith("#", StringComparison.Ordinal)) s = s.Substring(1);
            if (s.Length == 6
                && byte.TryParse(s.Substring(0, 2), System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture, out byte r)
                && byte.TryParse(s.Substring(2, 2), System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture, out byte g)
                && byte.TryParse(s.Substring(4, 2), System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture, out byte b))
                return (r, g, b);
            return (0xFF, 0x00, 0x00);
        }

        private static string FormatSteeringLockColor(byte r, byte g, byte b)
            => string.Format(System.Globalization.CultureInfo.InvariantCulture, "#{0:X2}{1:X2}{2:X2}", r, g, b);

        private double _steeringLockLightbarHoldMs = 80;
        public double SteeringLockLightbarHoldMs { get => _steeringLockLightbarHoldMs; set => SetProperty(ref _steeringLockLightbarHoldMs, Math.Clamp(value, 0, 2000)); }

        private double _steeringLockLightbarFadeMs = 250;
        public double SteeringLockLightbarFadeMs { get => _steeringLockLightbarFadeMs; set => SetProperty(ref _steeringLockLightbarFadeMs, Math.Clamp(value, 0, 5000)); }

        // ── Steering-lock lightbar color source + dedicated palette (#94) ──
        // Mirrors the macro lightbar's three modes (Fixed base color / RandomHue / PaletteStep).
        // The palette is dedicated to the steering lock, never shared with the Lighting group or
        // a macro. Per device, so it swaps with SelectedMappedDevice: the CSV setter rebuilds the
        // bound collection on every swap.
        private MacroLightbarColorSource _steeringLockLightbarColorSource = MacroLightbarColorSource.Fixed;
        public MacroLightbarColorSource SteeringLockLightbarColorSource
        {
            get => _steeringLockLightbarColorSource;
            set
            {
                if (SetProperty(ref _steeringLockLightbarColorSource, value))
                {
                    OnPropertyChanged(nameof(IsSteeringLockLightbarFixedColorVisible));
                    OnPropertyChanged(nameof(IsSteeringLockLightbarPaletteVisible));
                }
            }
        }

        /// <summary>Show the fixed-color picker only for the Fixed source.</summary>
        public bool IsSteeringLockLightbarFixedColorVisible => _steeringLockLightbarColorSource == MacroLightbarColorSource.Fixed;
        /// <summary>Show the dedicated palette editor only for the PaletteStep source.</summary>
        public bool IsSteeringLockLightbarPaletteVisible => _steeringLockLightbarColorSource == MacroLightbarColorSource.PaletteStep;

        private string _steeringLockLightbarPaletteCsv = string.Empty;
        public string SteeringLockLightbarPaletteCsv
        {
            get => _steeringLockLightbarPaletteCsv;
            set
            {
                string v = value ?? string.Empty;
                if (_steeringLockLightbarPaletteCsv == v) return;
                _steeringLockLightbarPaletteCsv = v;
                RebuildSteeringLockPaletteFromCsv();   // keep the bound collection in step (device swap)
                OnPropertyChanged();
            }
        }

        private System.Collections.ObjectModel.ObservableCollection<LightbarPaletteEntry> _steeringLockLightbarPalette;
        private bool _syncingSteeringLockPalette;

        /// <summary>Editable view of the steering-lock palette, bound by the card's ItemsControl.
        /// Edits write back to <see cref="SteeringLockLightbarPaletteCsv"/>.</summary>
        [System.Xml.Serialization.XmlIgnore]
        public System.Collections.ObjectModel.ObservableCollection<LightbarPaletteEntry> SteeringLockLightbarPalette
        {
            get
            {
                if (_steeringLockLightbarPalette == null)
                {
                    _steeringLockLightbarPalette = new System.Collections.ObjectModel.ObservableCollection<LightbarPaletteEntry>();
                    _steeringLockLightbarPalette.CollectionChanged += (_, e) =>
                    {
                        if (e.NewItems != null)
                            foreach (LightbarPaletteEntry n in e.NewItems) n.PropertyChanged += OnSteeringLockPaletteEntryChanged;
                        if (e.OldItems != null)
                            foreach (LightbarPaletteEntry o in e.OldItems) o.PropertyChanged -= OnSteeringLockPaletteEntryChanged;
                        SyncSteeringLockPaletteCsv();   // no-op while the guard is set (populate)
                    };
                    PopulateSteeringLockPalette(_steeringLockLightbarPaletteCsv);
                }
                return _steeringLockLightbarPalette;
            }
        }

        // (Re)fills the bound collection from a CSV. Manually unsubscribes before the Clear
        // (a Reset raises no OldItems), then lets CollectionChanged re-subscribe each Add.
        // Guarded so neither the clear nor the adds write back over the CSV being loaded.
        private void PopulateSteeringLockPalette(string csv)
        {
            _syncingSteeringLockPalette = true;
            try
            {
                foreach (var e in _steeringLockLightbarPalette) e.PropertyChanged -= OnSteeringLockPaletteEntryChanged;
                _steeringLockLightbarPalette.Clear();
                foreach (var (r, g, b) in ParseLightbarPaletteCsv(csv))
                    _steeringLockLightbarPalette.Add(new LightbarPaletteEntry { R = r, G = g, B = b });
            }
            finally { _syncingSteeringLockPalette = false; }
        }

        private void RebuildSteeringLockPaletteFromCsv()
        {
            if (_steeringLockLightbarPalette == null) return; // not materialized; getter builds it
            PopulateSteeringLockPalette(_steeringLockLightbarPaletteCsv);
            OnPropertyChanged(nameof(SteeringLockLightbarPalette));
        }

        private void OnSteeringLockPaletteEntryChanged(object sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (e.PropertyName is nameof(LightbarPaletteEntry.R) or nameof(LightbarPaletteEntry.G) or nameof(LightbarPaletteEntry.B))
                SyncSteeringLockPaletteCsv();
        }

        private void SyncSteeringLockPaletteCsv()
        {
            if (_syncingSteeringLockPalette || _steeringLockLightbarPalette == null) return;
            var sb = new System.Text.StringBuilder();
            for (int i = 0; i < _steeringLockLightbarPalette.Count; i++)
            {
                if (i > 0) sb.Append(',');
                var e = _steeringLockLightbarPalette[i];
                sb.Append($"{e.R:X2}{e.G:X2}{e.B:X2}");
            }
            string csv = sb.ToString();
            if (_steeringLockLightbarPaletteCsv != csv)
            {
                _steeringLockLightbarPaletteCsv = csv;   // direct write; the collection is already current
                OnPropertyChanged(nameof(SteeringLockLightbarPaletteCsv));
            }
        }

        private static System.Collections.Generic.IEnumerable<(byte r, byte g, byte b)> ParseLightbarPaletteCsv(string csv)
        {
            if (string.IsNullOrWhiteSpace(csv)) yield break;
            foreach (var raw in csv.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (raw.Length != 6) continue;
                if (byte.TryParse(raw.AsSpan(0, 2), System.Globalization.NumberStyles.HexNumber, null, out var r)
                 && byte.TryParse(raw.AsSpan(2, 2), System.Globalization.NumberStyles.HexNumber, null, out var g)
                 && byte.TryParse(raw.AsSpan(4, 2), System.Globalization.NumberStyles.HexNumber, null, out var b))
                    yield return (r, g, b);
            }
        }

        private ICommand _addSteeringLockPaletteColorCommand;
        public ICommand AddSteeringLockPaletteColorCommand => _addSteeringLockPaletteColorCommand ??= new RelayCommand(() =>
            SteeringLockLightbarPalette.Add(new LightbarPaletteEntry { R = 0xFF, G = 0xFF, B = 0xFF }));

        private ICommand _removeSteeringLockPaletteColorCommand;
        public ICommand RemoveSteeringLockPaletteColorCommand => _removeSteeringLockPaletteColorCommand ??= new RelayCommand<LightbarPaletteEntry>(entry =>
        { if (entry != null) SteeringLockLightbarPalette.Remove(entry); });

        // Per-channel color resets (match the other lightbar pickers); each resets its
        // channel to the #FF0000 default component, funneling through the hex setter.
        private ICommand _resetSteeringLockColorRCommand;
        public ICommand ResetSteeringLockColorRCommand => _resetSteeringLockColorRCommand ??= new RelayCommand(() => SteeringLockColorR = 0xFF);
        private ICommand _resetSteeringLockColorGCommand;
        public ICommand ResetSteeringLockColorGCommand => _resetSteeringLockColorGCommand ??= new RelayCommand(() => SteeringLockColorG = 0x00);
        private ICommand _resetSteeringLockColorBCommand;
        public ICommand ResetSteeringLockColorBCommand => _resetSteeringLockColorBCommand ??= new RelayCommand(() => SteeringLockColorB = 0x00);
        private ICommand _resetSteeringLockPulseCommand;
        public ICommand ResetSteeringLockPulseCommand => _resetSteeringLockPulseCommand ??= new RelayCommand(() => SteeringLockPulseMs = 80);
        private ICommand _resetSteeringLockLightbarHoldCommand;
        public ICommand ResetSteeringLockLightbarHoldCommand => _resetSteeringLockLightbarHoldCommand ??= new RelayCommand(() => SteeringLockLightbarHoldMs = 80);
        private ICommand _resetSteeringLockFadeCommand;
        public ICommand ResetSteeringLockFadeCommand => _resetSteeringLockFadeCommand ??= new RelayCommand(() => SteeringLockLightbarFadeMs = 250);

        // Per-channel resets (each channel defaults to off), matching the per-row reset
        // buttons on the sliders so every setting in the card has its own reset.
        private ICommand _resetSteeringLockRumbleCommand;
        public ICommand ResetSteeringLockRumbleCommand => _resetSteeringLockRumbleCommand ??= new RelayCommand(() => SteeringLockRumbleEnabled = false);
        private ICommand _resetSteeringLockTriggerVibCommand;
        public ICommand ResetSteeringLockTriggerVibCommand => _resetSteeringLockTriggerVibCommand ??= new RelayCommand(() => SteeringLockTriggerVibEnabled = false);
        private ICommand _resetSteeringLockLightbarCommand;
        public ICommand ResetSteeringLockLightbarCommand => _resetSteeringLockLightbarCommand ??= new RelayCommand(() => SteeringLockLightbarEnabled = false);
        private ICommand _resetSteeringLockResistanceCommand;
        public ICommand ResetSteeringLockResistanceCommand => _resetSteeringLockResistanceCommand ??= new RelayCommand(() => SteeringLockATResistanceEnabled = false);

        // Reset all steering-lock-feedback settings to defaults (every channel off, pulse
        // 80ms, fade 250ms, color #FF0000). Each setter fires PropertyChanged, which the
        // MainWindow handler turns into MarkDirty, so the reset persists like a manual edit.
        private ICommand _resetSteeringLockAllCommand;
        public ICommand ResetSteeringLockAllCommand => _resetSteeringLockAllCommand ??= new RelayCommand(() =>
        {
            SteeringLockRumbleEnabled = false;
            SteeringLockTriggerVibEnabled = false;
            SteeringLockLightbarEnabled = false;
            SteeringLockATResistanceEnabled = false;
            SteeringLockPulseMs = 80;
            SteeringLockLightbarHoldMs = 80;
            SteeringLockLightbarFadeMs = 250;
            SteeringLockLightbarColor = "#FF0000";
            SteeringLockLightbarColorSource = MacroLightbarColorSource.Fixed;
            SteeringLockLightbarPaletteCsv = string.Empty;
        });

        private double _constantForceX;
        public double ConstantForceX { get => _constantForceX; set => SetProperty(ref _constantForceX, Math.Clamp(value, -1.0, 1.0)); }

        private double _constantForceY;
        public double ConstantForceY { get => _constantForceY; set => SetProperty(ref _constantForceY, Math.Clamp(value, -1.0, 1.0)); }

        private ICommand _resetConstantForceXCommand;
        public ICommand ResetConstantForceXCommand => _resetConstantForceXCommand ??= new RelayCommand(() => ConstantForceX = 0);

        private ICommand _resetConstantForceYCommand;
        public ICommand ResetConstantForceYCommand => _resetConstantForceYCommand ??= new RelayCommand(() => ConstantForceY = 0);

        // ═══════════════════════════════════════════════
        //  #2: Expanded deadzone settings
        //  Per-axis X/Y, anti-deadzone, linear, trigger deadzones
        // ═══════════════════════════════════════════════

        /// <summary>
        /// Resets all per-slot settings to defaults. Called when a slot is deleted
        /// so the next controller created in the same slot starts clean.
        /// </summary>
        public void ResetAllSettings()
        {
            Model3DAppearances = "";
            ResetDeadZoneSettings();
            LeftSensitivityCurveX = "0,0;1,1";
            LeftSensitivityCurveY = "0,0;1,1";
            RightSensitivityCurveX = "0,0;1,1";
            RightSensitivityCurveY = "0,0;1,1";
            LeftTriggerSensitivityCurve = "0,0;1,1";
            RightTriggerSensitivityCurve = "0,0;1,1";
            ForceOverallGain = 100;
            ResetSteeringAngleRumble();
            LeftMotorStrength = 100;
            RightMotorStrength = 100;
            ImpulseOverallGain = 100;
            ImpulseLeftStrength = 100;
            ImpulseRightStrength = 100;
            ImpulseSwapTriggers = false;
            AtVibrationToImpulse = false;
            ConstantTriggerForceEnabled = false;
            ConstantTriggerForceLeft = 0;
            ConstantTriggerForceRight = 0;
            AudioRumbleTriggersEnabled = false;
            AudioRumbleTriggersSensitivity = 4.0;
            AudioRumbleTriggersCutoffHz = 80.0;
            AudioRumbleLeftTrigger = 100;
            AudioRumbleRightTrigger = 100;
            ConstantForceEnabled = false;
            ConstantForceX = 0;
            ConstantForceY = 0;
            // Macros are bound to the slot, not the physical device, so a
            // slot deletion has to drop them. Otherwise the next VC created
            // at this pad index inherits the deleted slot's macros. Their
            // sounds go with them. A looping sound would be unstoppable.
            PadForge.Common.Input.SoundMacroService.StopSlot(PadIndex);
            Macros.Clear();
            // So do the volume of those sounds and the devices the input
            // pickers leave out. Both are the controller's, kept under its
            // number outside every profile.
            SoundMasterVolume = 100;
            SetHiddenPickerDeviceKeys(null);

            // The slot's entire MappingSet is slot-scoped state and dies
            // with the slot. This used to scrub it one field at a time
            // (menus #9 B-17, rumble-audio #236, SOCD #240, shift layers +
            // Base trio), and every one of those was its own resurrection
            // bug because the scrub list trailed the structure: the fifth
            // missed member was the mapping ROWS themselves, so deleting a
            // VC and creating the same type at this index brought its
            // bindings back from the dead (the Any-Device rows visibly,
            // since they need no assigned device to hydrate or fire).
            // Swap the whole set for a fresh one so every field, including
            // the next one added, is covered by construction.
            //
            // Swap the reference, never mutate in place. The poll thread
            // walks the live set every frame without our lock
            // (ResolveActiveLayerMask, ApplyMappingSetToGamepad), and
            // DeleteSlot runs this BEFORE unassigning the slot's devices,
            // so it is still walking this very set. A single reference
            // write is the same discipline the row-paste path uses when it
            // replaces a slot's set wholesale.
            {
                var allSets = PadForge.Common.Input.SettingsManager.SlotMappingSets;
                if (allSets != null && PadIndex >= 0 && PadIndex < allSets.Length)
                {
                    allSets[PadIndex] = new Engine.Data.MappingSet();
                    // Wholesale set replacement is the structural change
                    // SourceKindRuntime.ResetForSlot exists for (same call
                    // the paste path makes): without it a winding
                    // accumulator or steering lock keyed (slot, target,
                    // srcIdx) survives into the next VC created here.
                    PadForge.Common.Input.InputManager.ResetSourceKindRuntimeForSlot(PadIndex);
                }
            }
            PadForge.Common.Input.RumbleAudioService.SilenceSlot(PadIndex);
            ReloadMenus();
            ReloadRumbleAudio();
            ReloadSocd();
            ReloadKeepAwake();
            // Page navigation state is per-VC too. Without these, the next
            // VC created at this index opened straight onto the deleted
            // VC's tab (owner re-report 2026-08-02: "takes me to the
            // mapping tab to the exact scrolled location") with its list
            // still narrowed to what was searched for there, and the stale
            // MappingsViewLoaded let the grid-to-domain writer treat the
            // dead grid as a source of truth inside the delete window.
            TakePagePlace(FirstPagePlace);
            MappingsViewLoaded = false;
            // The ViewModel half of the shift-layer clear above. Menus,
            // rumble-audio and SOCD each get their reload here; layers had
            // none, so the tab strip kept showing the deleted slot's layers
            // and ActiveLayerMask could still point at one of them.
            ActiveLayerMask = "Base";
            RebuildLayerTabs(null);

            // Per-device Lighting group configs live in this PadViewModel's
            // dictionary, keyed by physical device InstanceGuid — not on
            // UserSetting, so DeleteSlot's UserSetting removal does not
            // reach them. Without this clear, deleting a slot and later
            // remapping the same physical device to a new slot would
            // resurrect that device's prior lightbar mode / colors /
            // palette via GetOrAdd in EnsureDeviceSlotConfigsForMappedDevices,
            // and the saved XML would still carry the stale entries.
            _perDeviceSlotConfigs.Clear();
            DeviceConfig = new DeviceSlotConfig();

            // At the tail: the count setters fire rebuilds, and the window
            // above is already quiesced.
            ResetSlotOwnedConfigs();
        }

        /// <summary>Gives the page the Keyboard + Mouse, MIDI and layout
        /// settings of a new controller of its type and preset. A controller
        /// holds them under its number and not on a device, so no load mirror
        /// reaches them, and the next controller at the number would have the
        /// settings of the one before it. The layout is the preset's own:
        /// a new controller of the type and the preset the page still has
        /// changes neither, so nothing else would bring it.
        /// <para>In place, and never by replacing an instance, which is
        /// subscribed to once at startup. A page that has the settings already
        /// raises nothing, so a profile change runs this for every number it
        /// leaves without a controller.</para></summary>
        internal void ResetSlotOwnedConfigs()
        {
            if (Changes(KbmConfig, KbmConfig.ResetToDefaults)) NotifyKbmSurfacesChanged();
            if (Changes(MidiConfig, MidiConfig.ResetToDefaults) && _outputType == VirtualControllerType.Midi) RebuildMappings();
            var layout = new ExtendedSlotConfig();
            if (_outputType is VirtualControllerType.Extended or VirtualControllerType.Nintendo)
            {
                SeedExtendedConfigFromProfile(layout);
                // As the preset's setter leaves it.
                layout.Customize = string.Equals(_profileId, HMaestroProfileCatalog.CustomProfileId, System.StringComparison.Ordinal);
            }
            ExtendedConfig.TakeFrom(layout);
        }

        /// <summary>Whether <paramref name="write"/> changed a value of
        /// <paramref name="config"/>.</summary>
        private static bool Changes(System.ComponentModel.INotifyPropertyChanged config, System.Action write)
        {
            bool changed = false;
            void Heard(object sender, System.ComponentModel.PropertyChangedEventArgs e) => changed = true;
            config.PropertyChanged += Heard;
            write();
            config.PropertyChanged -= Heard;
            return changed;
        }

        /// <summary>Audit 2026-07-18 (transition-to-empty): clears the
        /// per-device config dictionary for a slot that is NOT created
        /// after a profile apply. Compaction shifts data down and the
        /// former tail index kept its dictionary, so creating a new slot
        /// there later and mapping the same device resurrected the old
        /// lighting / adaptive / synthetic-pressure config via GetOrAdd,
        /// the exact resurrection the DeleteSlot clear above prevents
        /// for the deleted index. DeviceConfig replacement is anchor-safe
        /// through the forwarder pattern.</summary>
        public void ClearPerDeviceConfigsForUncreatedSlot()
        {
            if (_perDeviceSlotConfigs.Count == 0) return;
            _perDeviceSlotConfigs.Clear();
            DeviceConfig = new DeviceSlotConfig();
        }

        /// <summary>Resets all deadzone, anti-deadzone, linear, and trigger settings to defaults.</summary>
        private void ResetDeadZoneSettings()
        {
            LeftDeadZoneShape = (int)DeadZoneShape.ScaledRadial;
            LeftDeadZoneX = 0; LeftDeadZoneY = 0;
            LeftAntiDeadZoneX = 0; LeftAntiDeadZoneY = 0;
            LeftLinear = 0;
            LeftStickSensitivity = 1.0;
            KbmMouseMomentum = false; KbmMouseMomentumGlide = 0.90;
            LeftCenterOffsetX = 0; LeftCenterOffsetY = 0;
            LeftMaxRangeX = 100; LeftMaxRangeY = 100;
            // The Neg twins and the calibration boundary map are part of the
            // same per-stick state the load mirror carries, so a slot delete
            // that skipped them handed the NEXT controller created at this
            // index the previous one's negative ranges and calibration
            // (round 34).
            LeftMaxRangeXNeg = 100; LeftMaxRangeYNeg = 100;
            LeftThumbBoundaryMap = "";
            RightDeadZoneShape = (int)DeadZoneShape.ScaledRadial;
            RightDeadZoneX = 0; RightDeadZoneY = 0;
            RightAntiDeadZoneX = 0; RightAntiDeadZoneY = 0;
            RightLinear = 0;
            RightStickSensitivity = 1.0;
            RightCenterOffsetX = 0; RightCenterOffsetY = 0;
            RightMaxRangeX = 100; RightMaxRangeY = 100;
            RightMaxRangeXNeg = 100; RightMaxRangeYNeg = 100;
            RightThumbBoundaryMap = "";
            LeftTriggerDeadZone = 0; LeftTriggerAntiDeadZone = 0; LeftTriggerMaxRange = 100;
            RightTriggerDeadZone = 0; RightTriggerAntiDeadZone = 0; RightTriggerMaxRange = 100;
        }

        // ── Left Stick ──
        private int _leftDeadZoneShape = (int)DeadZoneShape.ScaledRadial;
        private static readonly int MaxDeadZoneShape = Enum.GetValues(typeof(DeadZoneShape)).Length - 1;
        public int LeftDeadZoneShape { get => _leftDeadZoneShape; set => SetProperty(ref _leftDeadZoneShape, Math.Clamp(value, 0, MaxDeadZoneShape)); }

        private double _leftDeadZoneX;
        public double LeftDeadZoneX { get => _leftDeadZoneX; set => SetProperty(ref _leftDeadZoneX, Math.Clamp(value, 0, 100)); }

        private double _leftDeadZoneY;
        public double LeftDeadZoneY { get => _leftDeadZoneY; set => SetProperty(ref _leftDeadZoneY, Math.Clamp(value, 0, 100)); }

        private double _leftAntiDeadZoneX;
        public double LeftAntiDeadZoneX { get => _leftAntiDeadZoneX; set => SetProperty(ref _leftAntiDeadZoneX, Math.Clamp(value, 0, 100)); }

        private double _leftAntiDeadZoneY;
        public double LeftAntiDeadZoneY { get => _leftAntiDeadZoneY; set => SetProperty(ref _leftAntiDeadZoneY, Math.Clamp(value, 0, 100)); }

        private double _leftLinear;
        public double LeftLinear { get => _leftLinear; set => SetProperty(ref _leftLinear, Math.Clamp(value, 0, 100)); }
        private double _leftStickSensitivity = 1.0;
        public double LeftStickSensitivity { get => _leftStickSensitivity; set => SetProperty(ref _leftStickSensitivity, Math.Clamp(value, 0.1, 5.0)); }

        // ── Stick trackball (#291), KBM mouse stick only ──
        private bool _kbmMouseMomentum;
        public bool KbmMouseMomentum { get => _kbmMouseMomentum; set => SetProperty(ref _kbmMouseMomentum, value); }
        private double _kbmMouseMomentumGlide = 0.90;
        public double KbmMouseMomentumGlide { get => _kbmMouseMomentumGlide; set => SetProperty(ref _kbmMouseMomentumGlide, Math.Clamp(value, 0.80, 1.00)); }

        // ── Right Stick ──
        private int _rightDeadZoneShape = (int)DeadZoneShape.ScaledRadial;
        public int RightDeadZoneShape { get => _rightDeadZoneShape; set => SetProperty(ref _rightDeadZoneShape, Math.Clamp(value, 0, MaxDeadZoneShape)); }

        private double _rightDeadZoneX;
        public double RightDeadZoneX { get => _rightDeadZoneX; set => SetProperty(ref _rightDeadZoneX, Math.Clamp(value, 0, 100)); }

        private double _rightDeadZoneY;
        public double RightDeadZoneY { get => _rightDeadZoneY; set => SetProperty(ref _rightDeadZoneY, Math.Clamp(value, 0, 100)); }

        private double _rightAntiDeadZoneX;
        public double RightAntiDeadZoneX { get => _rightAntiDeadZoneX; set => SetProperty(ref _rightAntiDeadZoneX, Math.Clamp(value, 0, 100)); }

        private double _rightAntiDeadZoneY;
        public double RightAntiDeadZoneY { get => _rightAntiDeadZoneY; set => SetProperty(ref _rightAntiDeadZoneY, Math.Clamp(value, 0, 100)); }

        private double _rightLinear;
        public double RightLinear { get => _rightLinear; set => SetProperty(ref _rightLinear, Math.Clamp(value, 0, 100)); }
        private double _rightStickSensitivity = 1.0;
        public double RightStickSensitivity { get => _rightStickSensitivity; set => SetProperty(ref _rightStickSensitivity, Math.Clamp(value, 0.1, 5.0)); }

        // ── Sensitivity Curves (per-axis for sticks, serialized control point strings) ──
        private string _leftSensitivityCurveX = "0,0;1,1";
        public string LeftSensitivityCurveX { get => _leftSensitivityCurveX; set => SetProperty(ref _leftSensitivityCurveX, value ?? "0,0;1,1"); }
        private string _leftSensitivityCurveY = "0,0;1,1";
        public string LeftSensitivityCurveY { get => _leftSensitivityCurveY; set => SetProperty(ref _leftSensitivityCurveY, value ?? "0,0;1,1"); }

        private string _rightSensitivityCurveX = "0,0;1,1";
        public string RightSensitivityCurveX { get => _rightSensitivityCurveX; set => SetProperty(ref _rightSensitivityCurveX, value ?? "0,0;1,1"); }
        private string _rightSensitivityCurveY = "0,0;1,1";
        public string RightSensitivityCurveY { get => _rightSensitivityCurveY; set => SetProperty(ref _rightSensitivityCurveY, value ?? "0,0;1,1"); }

        private string _leftTriggerSensitivityCurve = "0,0;1,1";
        public string LeftTriggerSensitivityCurve { get => _leftTriggerSensitivityCurve; set => SetProperty(ref _leftTriggerSensitivityCurve, value ?? "0,0;1,1"); }

        private string _rightTriggerSensitivityCurve = "0,0;1,1";
        public string RightTriggerSensitivityCurve { get => _rightTriggerSensitivityCurve; set => SetProperty(ref _rightTriggerSensitivityCurve, value ?? "0,0;1,1"); }

        // ── Max Range ──
        private double _leftMaxRangeX = 100;
        public double LeftMaxRangeX { get => _leftMaxRangeX; set => SetProperty(ref _leftMaxRangeX, Math.Clamp(value, 1, 100)); }

        private double _leftMaxRangeY = 100;
        public double LeftMaxRangeY { get => _leftMaxRangeY; set => SetProperty(ref _leftMaxRangeY, Math.Clamp(value, 1, 100)); }

        private double _rightMaxRangeX = 100;
        public double RightMaxRangeX { get => _rightMaxRangeX; set => SetProperty(ref _rightMaxRangeX, Math.Clamp(value, 1, 100)); }

        private double _rightMaxRangeY = 100;
        public double RightMaxRangeY { get => _rightMaxRangeY; set => SetProperty(ref _rightMaxRangeY, Math.Clamp(value, 1, 100)); }

        // ── Max Range (negative direction) ──
        private double _leftMaxRangeXNeg = 100;
        public double LeftMaxRangeXNeg { get => _leftMaxRangeXNeg; set => SetProperty(ref _leftMaxRangeXNeg, Math.Clamp(value, 1, 100)); }

        private double _leftMaxRangeYNeg = 100;
        public double LeftMaxRangeYNeg { get => _leftMaxRangeYNeg; set => SetProperty(ref _leftMaxRangeYNeg, Math.Clamp(value, 1, 100)); }

        private double _rightMaxRangeXNeg = 100;
        public double RightMaxRangeXNeg { get => _rightMaxRangeXNeg; set => SetProperty(ref _rightMaxRangeXNeg, Math.Clamp(value, 1, 100)); }

        private double _rightMaxRangeYNeg = 100;
        public double RightMaxRangeYNeg { get => _rightMaxRangeYNeg; set => SetProperty(ref _rightMaxRangeYNeg, Math.Clamp(value, 1, 100)); }

        // ── Center Offsets ──
        private double _leftCenterOffsetX;
        public double LeftCenterOffsetX { get => _leftCenterOffsetX; set => SetProperty(ref _leftCenterOffsetX, Math.Clamp(value, -100, 100)); }

        private double _leftCenterOffsetY;
        public double LeftCenterOffsetY { get => _leftCenterOffsetY; set => SetProperty(ref _leftCenterOffsetY, Math.Clamp(value, -100, 100)); }

        private double _rightCenterOffsetX;
        public double RightCenterOffsetX { get => _rightCenterOffsetX; set => SetProperty(ref _rightCenterOffsetX, Math.Clamp(value, -100, 100)); }

        private double _rightCenterOffsetY;
        public double RightCenterOffsetY { get => _rightCenterOffsetY; set => SetProperty(ref _rightCenterOffsetY, Math.Clamp(value, -100, 100)); }

        // #174 boundary calibration: serialized per-angle maps, mirrored to/from
        // the StickConfigItem (which owns capture + the radar overlay) and
        // persisted to PadSetting.Left/RightThumbBoundaryMap. Empty = off.
        private string _leftThumbBoundaryMap = "";
        public string LeftThumbBoundaryMap { get => _leftThumbBoundaryMap; set => SetProperty(ref _leftThumbBoundaryMap, value ?? ""); }

        private string _rightThumbBoundaryMap = "";
        public string RightThumbBoundaryMap { get => _rightThumbBoundaryMap; set => SetProperty(ref _rightThumbBoundaryMap, value ?? ""); }

        // ── Triggers ──
        private double _leftTriggerDeadZone;
        public double LeftTriggerDeadZone { get => _leftTriggerDeadZone; set => SetProperty(ref _leftTriggerDeadZone, Math.Clamp(value, 0, 100)); }

        private double _rightTriggerDeadZone;
        public double RightTriggerDeadZone { get => _rightTriggerDeadZone; set => SetProperty(ref _rightTriggerDeadZone, Math.Clamp(value, 0, 100)); }

        private double _leftTriggerAntiDeadZone;
        public double LeftTriggerAntiDeadZone { get => _leftTriggerAntiDeadZone; set => SetProperty(ref _leftTriggerAntiDeadZone, Math.Clamp(value, 0, 100)); }

        private double _rightTriggerAntiDeadZone;
        public double RightTriggerAntiDeadZone { get => _rightTriggerAntiDeadZone; set => SetProperty(ref _rightTriggerAntiDeadZone, Math.Clamp(value, 0, 100)); }

        private double _leftTriggerMaxRange = 100;
        public double LeftTriggerMaxRange { get => _leftTriggerMaxRange; set => SetProperty(ref _leftTriggerMaxRange, Math.Clamp(value, 1, 100)); }

        private double _rightTriggerMaxRange = 100;
        public double RightTriggerMaxRange { get => _rightTriggerMaxRange; set => SetProperty(ref _rightTriggerMaxRange, Math.Clamp(value, 1, 100)); }

        // ── Backward compatibility shims ──
        // SettingsService and existing PadPage.xaml use LeftDeadZone/RightDeadZone.
        // Route to both X and Y axes so old code works transparently.
        public double LeftDeadZone
        {
            get => _leftDeadZoneX;
            set { LeftDeadZoneX = value; LeftDeadZoneY = value; }
        }

        public double RightDeadZone
        {
            get => _rightDeadZoneX;
            set { RightDeadZoneX = value; RightDeadZoneY = value; }
        }

        // ═══════════════════════════════════════════════
        //  Dynamic stick/trigger config items for the Sticks and Triggers groups.
        //  These collections drive the ItemsControl-based dynamic UI.
        //  For gamepad presets: 2 sticks, 2 triggers.
        //  For custom Extended: N sticks, M triggers.
        // ═══════════════════════════════════════════════

        public ObservableCollection<StickConfigItem> StickConfigs { get; } = new();
        public ObservableCollection<TriggerConfigItem> TriggerConfigs { get; } = new();

        private bool _syncingConfigItems;

        /// <summary>
        /// Rebuilds the StickConfigs collection based on the current output type.
        /// For Xbox / PlayStation (or Extended with gamepad preset): always 2 sticks (Left, Right).
        /// For Extended Custom: N sticks based on ThumbstickCount.
        /// </summary>
        public void RebuildStickConfigs()
        {
            foreach (var item in StickConfigs)
                item.PropertyChanged -= OnStickConfigPropertyChanged;
            StickConfigs.Clear();

            // VR: the Vr mapper reads no stick-tuning keys, so there is no
            // stick config surface to show.
            if (OutputType == VirtualControllerType.Vr)
                return;

            bool isKbm = OutputType == VirtualControllerType.KeyboardMouse;
            if (isKbm)
            {
                // KBM: stick 0 = Mouse X/Y, stick 1 = Scroll Wheel (Y-axis only)
                var mouse = new StickConfigItem(0, Strings.Instance.Pad_MouseMovement, -1, -1)
                    { IsPointerStick = true, IsMouseStick = true };
                SyncStickItemFromVm(mouse);
                mouse.PropertyChanged += OnStickConfigPropertyChanged;
                StickConfigs.Add(mouse);

                var scroll = new StickConfigItem(1, Strings.Instance.Stick_ScrollWheel, -1, -1)
                    { IsPointerStick = true };
                SyncStickItemFromVm(scroll);
                scroll.PropertyChanged += OnStickConfigPropertyChanged;
                StickConfigs.Add(scroll);
                // The device's steering, as for the sticks below.
                SteeringReloadCallback?.Invoke();
                return;
            }

            // Xbox / PlayStation use a fixed 2-stick gamepad grid;
            // Extended takes its stick count from the active HIDMaestro
            // profile via ExtendedConfig.
            int count = 2;
            bool isExtended = OutputType is VirtualControllerType.Extended
                or VirtualControllerType.Nintendo;
            if (isExtended)
                count = ExtendedConfig.ThumbstickCount;

            int[] axX = null, axY = null, trAx = null;
            if (isExtended && count > 0)
                ExtendedConfig.ComputeAxisLayout(out axX, out axY, out trAx);

            for (int i = 0; i < count; i++)
            {
                string title = isExtended
                    ? string.Format(Strings.Instance.Stick_Format, i + 1)
                    : i == 0 ? Strings.Instance.Stick_LeftThumbstick : Strings.Instance.Stick_RightThumbstick;
                int xiIdx = axX != null ? axX[i] : -1;
                int yiIdx = axY != null ? axY[i] : -1;
                string iconLabel = isExtended
                    ? (i + 1).ToString()
                    : i == 0 ? "L" : "R";
                // Boundary calibration for the two primary thumbsticks only
                // (#174): gamepad L/R and Extended sticks 0/1, which the Step 3
                // warp covers. Extended custom sticks 2+ are deferred.
                var item = new StickConfigItem(i, title, xiIdx, yiIdx, iconLabel,
                    supportsBoundaryCalibration: i <= 1)
                    { IsYDownPositive = isExtended };
                SyncStickItemFromVm(item);
                item.PropertyChanged += OnStickConfigPropertyChanged;
                StickConfigs.Add(item);
            }
            // Steering isn't in SyncStickItemFromVm, so the fresh items default to mode-off.
            // Re-load the selected device's steering into them (host wires this).
            SteeringReloadCallback?.Invoke();
        }

        /// <summary>
        /// Rebuilds the TriggerConfigs collection based on the current output type.
        /// For Xbox / PlayStation (or Extended with gamepad preset): always 2 triggers (Left, Right).
        /// For Extended Custom: N triggers based on TriggerCount.
        /// </summary>
        public void RebuildTriggerConfigs()
        {
            foreach (var item in TriggerConfigs)
                item.PropertyChanged -= OnTriggerConfigPropertyChanged;
            TriggerConfigs.Clear();

            // KBM has no triggers. Scroll is on Right Stick Y.
            if (OutputType == VirtualControllerType.KeyboardMouse)
                return;

            // VR: the Vr mapper reads no trigger-tuning keys.
            if (OutputType == VirtualControllerType.Vr)
                return;

            // Xbox / PlayStation use a fixed 2-trigger gamepad grid;
            // Extended takes its trigger count from the active HIDMaestro
            // profile via ExtendedConfig.
            int count = 2;
            bool isExtended = OutputType is VirtualControllerType.Extended
                or VirtualControllerType.Nintendo;
            if (isExtended)
                count = ExtendedConfig.TriggerCount;

            int[] axX = null, axY = null, trAx = null;
            if (isExtended && count > 0)
                ExtendedConfig.ComputeAxisLayout(out axX, out axY, out trAx);

            bool isPlayStation = OutputType == VirtualControllerType.PlayStation;
            for (int i = 0; i < count; i++)
            {
                string title = isExtended
                    ? string.Format(Strings.Instance.Trigger_Format, i + 1)
                    : i == 0 ? Strings.Instance.Btn_LeftTrigger : Strings.Instance.Btn_RightTrigger;
                int ai = trAx != null ? trAx[i] : -1;
                string iconLabel;
                bool iconRightSide;
                if (isExtended)
                {
                    iconLabel = (i + 1).ToString();
                    iconRightSide = (i % 2) == 1;
                }
                else if (isPlayStation)
                {
                    iconLabel = i == 0 ? "L2" : "R2";
                    iconRightSide = i == 1;
                }
                else
                {
                    iconLabel = i == 0 ? "LT" : "RT";
                    iconRightSide = i == 1;
                }
                var item = new TriggerConfigItem(i, title, ai, iconLabel, iconRightSide);
                SyncTriggerItemFromVm(item);
                item.PropertyChanged += OnTriggerConfigPropertyChanged;
                TriggerConfigs.Add(item);
            }
        }

        /// <summary>
        /// Pushes current VM deadzone properties into a StickConfigItem.
        /// Called on rebuild and when settings are loaded.
        /// </summary>
        public void SyncStickItemFromVm(StickConfigItem item)
        {
            _syncingConfigItems = true;
            try
            {
                switch (item.Index)
                {
                    case 0:
                        item.DeadZoneShape = (DeadZoneShape)LeftDeadZoneShape;
                        item.DeadZoneX = LeftDeadZoneX;
                        item.DeadZoneY = LeftDeadZoneY;
                        item.AntiDeadZoneX = LeftAntiDeadZoneX;
                        item.AntiDeadZoneY = LeftAntiDeadZoneY;
                        item.Linear = LeftLinear;
                        item.Sensitivity = LeftStickSensitivity;
                        item.MomentumEnabled = KbmMouseMomentum;
                        item.MomentumGlide = KbmMouseMomentumGlide;
                        item.SensitivityCurveX = LeftSensitivityCurveX;
                        item.SensitivityCurveY = LeftSensitivityCurveY;
                        item.MaxRangeX = LeftMaxRangeX;
                        item.MaxRangeY = LeftMaxRangeY;
                        item.MaxRangeXNeg = LeftMaxRangeXNeg;
                        item.MaxRangeYNeg = LeftMaxRangeYNeg;
                        item.CenterOffsetX = LeftCenterOffsetX;
                        item.CenterOffsetY = LeftCenterOffsetY;
                        item.BoundaryMap = LeftThumbBoundaryMap;
                        break;
                    case 1:
                        item.DeadZoneShape = (DeadZoneShape)RightDeadZoneShape;
                        item.DeadZoneX = RightDeadZoneX;
                        item.DeadZoneY = RightDeadZoneY;
                        item.AntiDeadZoneX = RightAntiDeadZoneX;
                        item.AntiDeadZoneY = RightAntiDeadZoneY;
                        item.Linear = RightLinear;
                        item.Sensitivity = RightStickSensitivity;
                        item.SensitivityCurveX = RightSensitivityCurveX;
                        item.SensitivityCurveY = RightSensitivityCurveY;
                        item.MaxRangeX = RightMaxRangeX;
                        item.MaxRangeY = RightMaxRangeY;
                        item.MaxRangeXNeg = RightMaxRangeXNeg;
                        item.MaxRangeYNeg = RightMaxRangeYNeg;
                        item.CenterOffsetX = RightCenterOffsetX;
                        item.CenterOffsetY = RightCenterOffsetY;
                        item.BoundaryMap = RightThumbBoundaryMap;
                        break;
                }
            }
            finally { _syncingConfigItems = false; }
        }

        /// <summary>
        /// Pushes current VM trigger properties into a TriggerConfigItem.
        /// </summary>
        public void SyncTriggerItemFromVm(TriggerConfigItem item)
        {
            _syncingConfigItems = true;
            try
            {
                switch (item.Index)
                {
                    case 0:
                        item.DeadZone = LeftTriggerDeadZone;
                        item.MaxRange = LeftTriggerMaxRange;
                        item.AntiDeadZone = LeftTriggerAntiDeadZone;
                        item.SensitivityCurve = LeftTriggerSensitivityCurve;
                        break;
                    case 1:
                        item.DeadZone = RightTriggerDeadZone;
                        item.MaxRange = RightTriggerMaxRange;
                        item.AntiDeadZone = RightTriggerAntiDeadZone;
                        item.SensitivityCurve = RightTriggerSensitivityCurve;
                        break;
                }
            }
            finally { _syncingConfigItems = false; }
        }

        /// <summary>
        /// Syncs all StickConfigItem values back from current VM properties.
        /// Called after settings are loaded/pasted.
        /// </summary>
        public void SyncAllConfigItemsFromVm()
        {
            foreach (var item in StickConfigs)
                SyncStickItemFromVm(item);
            foreach (var item in TriggerConfigs)
                SyncTriggerItemFromVm(item);
        }

        /// <summary>Invoked at the end of <see cref="RebuildStickConfigs"/> so the host can
        /// re-load the selected assigned device's steering into the freshly-rebuilt items
        /// (rebuild resets steering to defaults and SyncStickItemFromVm doesn't cover it).</summary>
        public System.Action SteeringReloadCallback { get; set; }

        /// <summary>Loads each stick's steering mode + tunables from the SELECTED assigned
        /// device's stored values, with the dirty callback suppressed (mirrors the guarded
        /// deadzone sync). Steering is per assigned device, so this runs on every device
        /// select and after a rebuild. <paramref name="get"/> resolves a steering key
        /// (e.g. "Stick0SteerKind") for the selected device. Steering has no flat VM mirror
        /// property, so it loads straight onto the items.</summary>
        public void LoadSteeringConfigItems(System.Func<string, string> get)
        {
            if (get == null) return;
            bool prev = _syncingConfigItems;
            _syncingConfigItems = true;
            try
            {
                foreach (var stick in StickConfigs)
                {
                    int g = stick.Index;
                    if (g < 0) continue;
                    stick.SetSteeringKind(get($"Stick{g}SteerKind"));
                    stick.WindRangeDeg = ParseSteerDouble(get($"Stick{g}SteerWindRange"), 900);
                    stick.WindPower = ParseSteerDouble(get($"Stick{g}SteerWindPower"), 1);
                    stick.WindUnwindRate = ParseSteerDouble(get($"Stick{g}SteerWindUnwind"), 1800);
                    stick.AngleInnerDz = ParseSteerDouble(get($"Stick{g}SteerAngleInner"), 0);
                    stick.AngleOuterDz = ParseSteerDouble(get($"Stick{g}SteerAngleOuter"), 10);
                    stick.SteerStickDeadZone = ParseSteerDouble(get($"Stick{g}SteerDeadZone"), 15);
                    // Motion-lean tuning moved to Motion Steering (loaded separately).
                }
            }
            finally { _syncingConfigItems = prev; }
        }

        private static double ParseSteerDouble(string s, double dflt)
            => double.TryParse(s, System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out double v) && double.IsFinite(v) ? v : dflt;

        // Persisted stick-config property names. PropertyChanged on any other
        // property (LiveX/LiveY/RawX/RawY/LiveInputX/LiveInputY/IsCalibrating
        // and computed display siblings) is a per-frame UI update, not a
        // user-config change — must not flag the document dirty.
        private static readonly System.Collections.Generic.HashSet<string> StickConfigPropertyNames = new()
        {
            nameof(StickConfigItem.DeadZoneShape),
            nameof(StickConfigItem.DeadZoneX), nameof(StickConfigItem.DeadZoneY),
            nameof(StickConfigItem.AntiDeadZoneX), nameof(StickConfigItem.AntiDeadZoneY),
            nameof(StickConfigItem.Linear),
            // The stick speed knob. Curves own the response shape for gamepad
            // sticks, but keyboard-and-mouse sticks are RATE outputs and this
            // is their live control, so it is a persisted user-config value
            // like every other entry here. It was the one member of the
            // OnStickConfigPropertyChanged switch missing from this set, so
            // moving the slider mirrored into Left/RightStickSensitivity and
            // never flagged the document dirty. The new speed was discarded
            // on save and the knob snapped back on next load.
            nameof(StickConfigItem.Sensitivity),
            nameof(StickConfigItem.SensitivityCurveX), nameof(StickConfigItem.SensitivityCurveY),
            nameof(StickConfigItem.MaxRangeX), nameof(StickConfigItem.MaxRangeY),
            nameof(StickConfigItem.MaxRangeXNeg), nameof(StickConfigItem.MaxRangeYNeg),
            nameof(StickConfigItem.CenterOffsetX), nameof(StickConfigItem.CenterOffsetY),
            nameof(StickConfigItem.BoundaryMap), // #174 boundary calibration
            // Steering (#94). Without these, changing the steering mode / tunables
            // never marks the profile dirty, so the selection is dropped on save.
            nameof(StickConfigItem.SteeringModeIndex),
            nameof(StickConfigItem.WindRangeDeg), nameof(StickConfigItem.WindPower), nameof(StickConfigItem.WindUnwindRate),
            nameof(StickConfigItem.AngleInnerDz), nameof(StickConfigItem.AngleOuterDz),
            nameof(StickConfigItem.SteerStickDeadZone),
            // Stick trackball (#291): without these the Momentum edits
            // mirror into the VM and never flag the document dirty.
            nameof(StickConfigItem.MomentumEnabled), nameof(StickConfigItem.MomentumGlide),
        };

        private static readonly System.Collections.Generic.HashSet<string> TriggerConfigPropertyNames = new()
        {
            nameof(TriggerConfigItem.DeadZone),
            nameof(TriggerConfigItem.MaxRange),
            nameof(TriggerConfigItem.AntiDeadZone),
            nameof(TriggerConfigItem.SensitivityCurve),
        };

        private void OnStickConfigPropertyChanged(object sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (_syncingConfigItems) return;
            if (sender is not StickConfigItem item) return;

            bool isConfigProp = e.PropertyName != null && StickConfigPropertyNames.Contains(e.PropertyName);

            // Sync changed property back to VM
            switch (item.Index)
            {
                case 0:
                    switch (e.PropertyName)
                    {
                        case nameof(StickConfigItem.DeadZoneShape): LeftDeadZoneShape = (int)item.DeadZoneShape; break;
                        case nameof(StickConfigItem.DeadZoneX): LeftDeadZoneX = item.DeadZoneX; break;
                        case nameof(StickConfigItem.DeadZoneY): LeftDeadZoneY = item.DeadZoneY; break;
                        case nameof(StickConfigItem.AntiDeadZoneX): LeftAntiDeadZoneX = item.AntiDeadZoneX; break;
                        case nameof(StickConfigItem.AntiDeadZoneY): LeftAntiDeadZoneY = item.AntiDeadZoneY; break;
                        case nameof(StickConfigItem.Linear): LeftLinear = item.Linear; break;
                        case nameof(StickConfigItem.Sensitivity): LeftStickSensitivity = item.Sensitivity; break;
                        case nameof(StickConfigItem.MomentumEnabled): KbmMouseMomentum = item.MomentumEnabled; break;
                        case nameof(StickConfigItem.MomentumGlide): KbmMouseMomentumGlide = item.MomentumGlide; break;
                        case nameof(StickConfigItem.SensitivityCurveX): LeftSensitivityCurveX = item.SensitivityCurveX; break;
                        case nameof(StickConfigItem.SensitivityCurveY): LeftSensitivityCurveY = item.SensitivityCurveY; break;
                        case nameof(StickConfigItem.MaxRangeX): LeftMaxRangeX = item.MaxRangeX; break;
                        case nameof(StickConfigItem.MaxRangeY): LeftMaxRangeY = item.MaxRangeY; break;
                        case nameof(StickConfigItem.MaxRangeXNeg): LeftMaxRangeXNeg = item.MaxRangeXNeg; break;
                        case nameof(StickConfigItem.MaxRangeYNeg): LeftMaxRangeYNeg = item.MaxRangeYNeg; break;
                        case nameof(StickConfigItem.CenterOffsetX): LeftCenterOffsetX = item.CenterOffsetX; break;
                        case nameof(StickConfigItem.CenterOffsetY): LeftCenterOffsetY = item.CenterOffsetY; break;
                        case nameof(StickConfigItem.BoundaryMap): LeftThumbBoundaryMap = item.BoundaryMap; break;
                    }
                    if (isConfigProp) ConfigItemDirtyCallback?.Invoke();
                    break;
                case 1:
                    switch (e.PropertyName)
                    {
                        case nameof(StickConfigItem.DeadZoneShape): RightDeadZoneShape = (int)item.DeadZoneShape; break;
                        case nameof(StickConfigItem.DeadZoneX): RightDeadZoneX = item.DeadZoneX; break;
                        case nameof(StickConfigItem.DeadZoneY): RightDeadZoneY = item.DeadZoneY; break;
                        case nameof(StickConfigItem.AntiDeadZoneX): RightAntiDeadZoneX = item.AntiDeadZoneX; break;
                        case nameof(StickConfigItem.AntiDeadZoneY): RightAntiDeadZoneY = item.AntiDeadZoneY; break;
                        case nameof(StickConfigItem.Linear): RightLinear = item.Linear; break;
                        case nameof(StickConfigItem.Sensitivity): RightStickSensitivity = item.Sensitivity; break;
                        case nameof(StickConfigItem.SensitivityCurveX): RightSensitivityCurveX = item.SensitivityCurveX; break;
                        case nameof(StickConfigItem.SensitivityCurveY): RightSensitivityCurveY = item.SensitivityCurveY; break;
                        case nameof(StickConfigItem.MaxRangeX): RightMaxRangeX = item.MaxRangeX; break;
                        case nameof(StickConfigItem.MaxRangeY): RightMaxRangeY = item.MaxRangeY; break;
                        case nameof(StickConfigItem.MaxRangeXNeg): RightMaxRangeXNeg = item.MaxRangeXNeg; break;
                        case nameof(StickConfigItem.MaxRangeYNeg): RightMaxRangeYNeg = item.MaxRangeYNeg; break;
                        case nameof(StickConfigItem.CenterOffsetX): RightCenterOffsetX = item.CenterOffsetX; break;
                        case nameof(StickConfigItem.CenterOffsetY): RightCenterOffsetY = item.CenterOffsetY; break;
                        case nameof(StickConfigItem.BoundaryMap): RightThumbBoundaryMap = item.BoundaryMap; break;
                    }
                    if (isConfigProp) ConfigItemDirtyCallback?.Invoke();
                    break;
                default:
                    // Extended custom sticks 2+: values stored directly on ConfigItem,
                    // persisted via SettingsService.UpdatePadSettingsFromViewModels.
                    if (isConfigProp) ConfigItemDirtyCallback?.Invoke();
                    break;
            }

            // A steering-mode switch (including Reset all setting it back to Direct) must
            // re-stamp the engine's MappingSet now, not on the 2s autosave, or the stick
            // keeps steering after the reset / mode change.
            if (e.PropertyName == nameof(StickConfigItem.SteeringModeIndex))
                SteeringModeChangedCallback?.Invoke();
        }

        private void OnTriggerConfigPropertyChanged(object sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (_syncingConfigItems) return;
            if (sender is not TriggerConfigItem item) return;

            bool isConfigProp = e.PropertyName != null && TriggerConfigPropertyNames.Contains(e.PropertyName);

            switch (item.Index)
            {
                case 0:
                    switch (e.PropertyName)
                    {
                        case nameof(TriggerConfigItem.DeadZone): LeftTriggerDeadZone = item.DeadZone; break;
                        case nameof(TriggerConfigItem.MaxRange): LeftTriggerMaxRange = item.MaxRange; break;
                        case nameof(TriggerConfigItem.AntiDeadZone): LeftTriggerAntiDeadZone = item.AntiDeadZone; break;
                        case nameof(TriggerConfigItem.SensitivityCurve): LeftTriggerSensitivityCurve = item.SensitivityCurve; break;
                    }
                    if (isConfigProp) ConfigItemDirtyCallback?.Invoke();
                    break;
                case 1:
                    switch (e.PropertyName)
                    {
                        case nameof(TriggerConfigItem.DeadZone): RightTriggerDeadZone = item.DeadZone; break;
                        case nameof(TriggerConfigItem.MaxRange): RightTriggerMaxRange = item.MaxRange; break;
                        case nameof(TriggerConfigItem.AntiDeadZone): RightTriggerAntiDeadZone = item.AntiDeadZone; break;
                        case nameof(TriggerConfigItem.SensitivityCurve): RightTriggerSensitivityCurve = item.SensitivityCurve; break;
                    }
                    if (isConfigProp) ConfigItemDirtyCallback?.Invoke();
                    break;
                default:
                    // Extended custom triggers 2+: values stored directly on ConfigItem,
                    // persisted via SettingsService.UpdatePadSettingsFromViewModels.
                    if (isConfigProp) ConfigItemDirtyCallback?.Invoke();
                    break;
            }
        }

        // ═══════════════════════════════════════════════
        //  #4: Macro system — foundation
        // ═══════════════════════════════════════════════

        /// <summary>Macros configured for this pad slot.</summary>
        public ObservableCollection<MacroItem> Macros { get; } = new();

        private MacroItem _selectedMacro;

        public MacroItem SelectedMacro
        {
            get => _selectedMacro;
            set
            {
                if (SetProperty(ref _selectedMacro, value))
                {
                    OnPropertyChanged(nameof(HasSelectedMacro));
                    OnPropertyChanged(nameof(ListedMacro));
                    _removeMacroCommand?.NotifyCanExecuteChanged();
                    // CommunityToolkit RelayCommand doesn't auto-requery, so the
                    // selection-gated macro commands stay disabled until told (#112).
                    _duplicateMacroCommand?.NotifyCanExecuteChanged();
                    _copyMacroCommand?.NotifyCanExecuteChanged();
                }
            }
        }

        public bool HasSelectedMacro => _selectedMacro != null;

        private RelayCommand _addMacroCommand;
        public RelayCommand AddMacroCommand =>
            _addMacroCommand ??= new RelayCommand(() =>
            {
                var macro = new MacroItem
                {
                    PadIndex = PadIndex,
                    Name = string.Format(System.Globalization.CultureInfo.CurrentCulture, Strings.Instance.Macro_Default_Format, Macros.Count + 1),
                    ButtonStyle = MacroButtonNames.DeriveStyle(_outputType, _profileId),
                    RawProfileId = SlotRawProfileId,
                    CarriesPressure = SlotCarriesPressure
                };
                Macros.Add(macro);
                SelectedMacro = macro;
                ShowMacrosPart(MacrosTabIndex);
            });

        private RelayCommand _removeMacroCommand;
        public RelayCommand RemoveMacroCommand =>
            _removeMacroCommand ??= new RelayCommand(() =>
            {
                if (_selectedMacro != null)
                {
                    Macros.Remove(_selectedMacro);
                    SelectedMacro = Macros.LastOrDefault();
                }
            }, () => HasSelectedMacro);

        private RelayCommand _duplicateMacroCommand;
        /// <summary>Duplicates the selected macro within this slot (#112). The clone
        /// round-trips through the macro DTO, so it is a deep copy and the runtime-only
        /// execution state (IsExecuting, CurrentActionIndex, ...) drops away. A macro
        /// that is mid-fire keeps firing to completion; the clone starts cold.</summary>
        public RelayCommand DuplicateMacroCommand =>
            _duplicateMacroCommand ??= new RelayCommand(() =>
            {
                if (_selectedMacro == null) return;
                var data = SettingsService.BuildMacroDataForMacro(_selectedMacro, PadIndex);
                var clone = SettingsService.LoadMacroFromData(data, OutputType, ExtendedConfig?.ButtonCount, ProfileId);
                clone.PadIndex = PadIndex;
                clone.Name = string.Format(Strings.Instance.Macro_CopyNameFormat, _selectedMacro.Name);
                Macros.Add(clone);
                SelectedMacro = clone;
                ShowMacrosPart(MacrosTabIndex);
            }, () => HasSelectedMacro);

        // Macro clipboard (#112). The View layer (MainWindow) owns the clipboard
        // and the device picker, so these mirror the slot Copy / Paste / Copy From
        // triplet: the command raises an event, MainWindow does the work.
        public event EventHandler CopyMacroRequested;
        private RelayCommand _copyMacroCommand;
        public RelayCommand CopyMacroCommand =>
            _copyMacroCommand ??= new RelayCommand(
                () => CopyMacroRequested?.Invoke(this, EventArgs.Empty),
                () => HasSelectedMacro);

        public event EventHandler PasteMacroRequested;
        private RelayCommand _pasteMacroCommand;
        public RelayCommand PasteMacroCommand =>
            _pasteMacroCommand ??= new RelayCommand(() =>
            {
                ShowMacrosPart(MacrosTabIndex);
                PasteMacroRequested?.Invoke(this, EventArgs.Empty);
            });

        /// <summary>A program's Paste of a macro (#600): the paste lands the
        /// text its question card read (<see cref="PasteTextEventArgs"/>),
        /// and the clipboard is not read again.</summary>
        internal void PasteMacroText(string text)
        {
            ShowMacrosPart(MacrosTabIndex);
            PasteMacroRequested?.Invoke(this, new PasteTextEventArgs(text));
        }

        /// <summary>VC-level Copy From (#112): pull macros from another virtual
        /// controller into this one, mirroring the header More's Copy From. MainWindow
        /// shows the VC picker and does the copy.</summary>
        public event EventHandler CopyMacroFromRequested;
        private RelayCommand _copyMacroFromCommand;
        public RelayCommand CopyMacroFromCommand =>
            _copyMacroFromCommand ??= new RelayCommand(() =>
            {
                ShowMacrosPart(MacrosTabIndex);
                CopyMacroFromRequested?.Invoke(this, EventArgs.Empty);
            });

        // ═══════════════════════════════════════════════
        //  Radial / touch menus (#9 B-17). Slot-level, like Macros.
        //  The VM wraps the LIVE MenuDefinitionEntry list on this slot's
        //  MappingSet (write-through); every edit fires
        //  ConfigItemDirtyCallback so the autosave path persists the set.
        // ═══════════════════════════════════════════════

        /// <summary>Menus configured for this pad slot.</summary>
        public ObservableCollection<MenuEditorItem> Menus { get; } = new();

        /// <summary>
        /// Callback invoked after a structural menu change (add / remove /
        /// duplicate, kind, cell count, center cell, enabled) that changes
        /// which "Menu N Item K" descriptors exist. Wired by MainWindow to
        /// InputService.RefreshAvailableInputsForSlot so the Mappings and
        /// macro pickers stop offering stale entries. Label / name typing
        /// must NOT invoke it.
        /// </summary>
        public Action MenusStructureChanged { get; set; }

        private MenuEditorItem _selectedMenu;

        public MenuEditorItem SelectedMenu
        {
            get => _selectedMenu;
            set
            {
                if (SetProperty(ref _selectedMenu, value))
                {
                    OnPropertyChanged(nameof(HasSelectedMenu));
                    OnPropertyChanged(nameof(ListedMenu));
                    _removeMenuCommand?.NotifyCanExecuteChanged();
                    _duplicateMenuCommand?.NotifyCanExecuteChanged();
                }
            }
        }

        public bool HasSelectedMenu => _selectedMenu != null;

        private PadForge.Engine.Data.MappingSet SlotMenuSet
        {
            get
            {
                var sets = PadForge.Common.Input.SettingsManager.SlotMappingSets;
                if (sets == null || PadIndex < 0 || PadIndex >= sets.Length) return null;
                return sets[PadIndex] ??= new PadForge.Engine.Data.MappingSet();
            }
        }

        /// <summary>Rebuilds the Menus collection from this slot's live
        /// MappingSet. Called from <see cref="RebuildMappings"/> so profile
        /// applies, Workshop imports, and output-type changes all refresh
        /// the tab (the reset-mirror leg: Reset to Defaults replaces the
        /// slot sets and lands here too).</summary>
        public void ReloadMenus()
        {
            Menus.Clear();
            var set = SlotMenuSet;
            if (set?.Menus != null)
            {
                foreach (var entry in set.Menus)
                {
                    if (entry == null) continue;
                    var vm = new MenuEditorItem(entry);
                    ApplyMenuButtonStyle(vm);
                    vm.Changed += OnMenuEdited;
                    Menus.Add(vm);
                }
            }
            SelectedMenu = Menus.Count > 0 ? Menus[0] : null;
            RefreshMenuLinks();
        }

        private void OnMenuEdited()
        {
            RefreshMenuLinks();
            ConfigItemDirtyCallback?.Invoke();
        }

        /// <summary>This slot's menus, live, for the Open Menu cells and macro
        /// steps (#630), and for a copy of its macros, which names them.</summary>
        internal IReadOnlyList<PadForge.Engine.Menus.MenuDefinitionEntry> SlotMenus() => SlotMenuSet?.Menus;

        /// <summary>The menus' numbers and names, as the Open Menu cells and
        /// steps last showed them.</summary>
        private List<(int Id, string Name)> _shownMenuNames = new();

        /// <summary>Follows the slot's menus where another place names them
        /// (#630). A menu that came, went or took another name shows in every
        /// Open Menu cell and step, which hold its number. They are raised only
        /// then, since a raise on a step counts as an edit and saves the
        /// settings. The line under an empty Opens With depends on more of the
        /// other menus than their names, so it is read again every
        /// time.</summary>
        private void RefreshMenuLinks()
        {
            var names = new List<(int Id, string Name)>();
            var entries = SlotMenus();
            if (entries != null)
                foreach (var entry in entries)
                    if (entry != null) names.Add((entry.MenuId, entry.Name));
            if (!names.SequenceEqual(_shownMenuNames))
            {
                _shownMenuNames = names;
                foreach (var menu in Menus) menu.RefreshCellsAfterExternalEdit();
                foreach (var macro in Macros)
                    foreach (var step in macro.Actions)
                        if (step.IsOpenMenuType) step.RefreshOpenMenu();
            }
            foreach (var menu in Menus) menu.RefreshOpenerLine();
        }

        /// <summary>Settles the Open Menu steps of macros that come from
        /// another controller, or whose controller got other menus (#630).
        /// <paramref name="from"/> is the menus their numbers mean, or null
        /// where nobody knows, and then the numbers stay. A step takes the
        /// number of this slot's menu of the same kind and name. Where the slot
        /// has none, the step opens nothing and says so, as after the menu's
        /// removal: it keeps a number no menu here has, and takes a new one
        /// where another menu has its own.</summary>
        internal void SettleOpenMenus(IEnumerable<MacroItem> macros,
            IReadOnlyList<PadForge.Engine.Menus.MenuDefinitionEntry> from)
        {
            var set = SlotMenuSet;
            if (set == null || from == null) return;
            var named = macros.SelectMany(m => m.Actions).Where(a => a.IsOpenMenuType && a.OpenMenuId > 0)
                .GroupBy(a => a.OpenMenuId).ToList();
            if (named.Count == 0) return;
            int free = Math.Max(NextMenuId(set), named.Max(steps => steps.Key) + 1);
            foreach (var steps in named)
            {
                int number = steps.Key;
                var menu = OpenMenuTargets.SameAs(set.Menus, PadForge.Engine.Menus.MenuLinks.Find(from, number));
                if (menu != null) number = menu.MenuId;
                else if (PadForge.Engine.Menus.MenuLinks.Find(set.Menus, number) != null) number = free++;
                if (number == steps.Key) continue;
                foreach (var step in steps)
                {
                    step.OpenMenuId = number;
                    step.RefreshOpenMenu();
                }
            }
        }

        /// <summary>The number of a new menu: one past every menu's, and past
        /// every number something here still names, so a new menu never stands
        /// in for one that was removed. An Open Menu cell or step holds the
        /// number alone (#630). A mapping, a layer, a menu's own input, a
        /// macro's trigger and an engage button of one of the slot's devices
        /// name a cell, "Menu 2 Item 1", which any of their texts may
        /// hold.</summary>
        private int NextMenuId(PadForge.Engine.Data.MappingSet set)
        {
            int last = 0;
            foreach (var menu in set.Menus)
            {
                if (menu == null) continue;
                last = Math.Max(last, menu.MenuId);
                if (menu.Items == null) continue;
                foreach (var item in menu.Items)
                    if (item != null) last = Math.Max(last, item.OpenMenuId);
            }
            foreach (var macro in Macros)
                foreach (var step in macro.Actions)
                    if (step.IsOpenMenuType) last = Math.Max(last, step.OpenMenuId);

            // A text may hold more than the cell, as a device's gyro activation
            // does, so the number is looked for anywhere in it.
            void Read(string text)
            {
                foreach (System.Text.RegularExpressions.Match cell in
                    System.Text.RegularExpressions.Regex.Matches(text, @"Menu (\d+) Item \d"))
                    if (int.TryParse(cell.Groups[1].Value, out int number)) last = Math.Max(last, number);
            }
            ConfigDeviceReferences.EachText(set, Read);
            ConfigDeviceReferences.EachText(Macros, Read);
            var devices = SettingsManager.UserSettings;
            if (devices != null)
                lock (devices.SyncRoot)
                    foreach (var device in devices.Items)
                        if (device != null && device.MapTo == PadIndex)
                            ConfigDeviceReferences.EachText(device.GetPadSetting(), Read);
            // A device's other settings on this slot name one input, the one
            // that engages its haptic mirror.
            foreach (var config in PerDeviceSlotConfigs.Values) Read(config?.AudioMirrorEngageButton ?? "");
            return last + 1;
        }

        private RelayCommand _addMenuCommand;
        public RelayCommand AddMenuCommand =>
            _addMenuCommand ??= new RelayCommand(() =>
            {
                var set = SlotMenuSet;
                if (set == null) return;
                int id = NextMenuId(set);
                var entry = new PadForge.Engine.Menus.MenuDefinitionEntry
                {
                    MenuId = id,
                    Name = string.Format(Strings.Instance.Menu_NewNameFormat, id),
                };
                InputService.EditMenuConfiguration(PadIndex, () => set.Menus.Add(entry), entry.MenuId);
                var vm = new MenuEditorItem(entry);
                ApplyMenuButtonStyle(vm);
                vm.Changed += OnMenuEdited;
                Menus.Add(vm);
                SelectedMenu = vm;
                ShowMacrosPart(MenusTabIndex);
                OnMenuEdited();
                MenusStructureChanged?.Invoke();
            });

        private RelayCommand _removeMenuCommand;
        public RelayCommand RemoveMenuCommand =>
            _removeMenuCommand ??= new RelayCommand(() =>
            {
                var vm = _selectedMenu;
                if (vm == null) return;
                InputService.EditMenuConfiguration(PadIndex,
                    () => SlotMenuSet?.Menus.Remove(vm.Entry), vm.Entry.MenuId);
                Menus.Remove(vm);
                SelectedMenu = Menus.LastOrDefault();
                OnMenuEdited();
                MenusStructureChanged?.Invoke();
            }, () => HasSelectedMenu);

        private RelayCommand _duplicateMenuCommand;
        public RelayCommand DuplicateMenuCommand =>
            _duplicateMenuCommand ??= new RelayCommand(() =>
            {
                var vm = _selectedMenu;
                var set = SlotMenuSet;
                if (vm == null || set == null) return;
                var clone = vm.Entry.Clone();
                clone.MenuId = NextMenuId(set);
                clone.Name = string.Format(Strings.Instance.Macro_CopyNameFormat, vm.Entry.Name);
                InputService.EditMenuConfiguration(PadIndex, () => set.Menus.Add(clone), clone.MenuId);
                var cloneVm = new MenuEditorItem(clone);
                ApplyMenuButtonStyle(cloneVm);
                cloneVm.Changed += OnMenuEdited;
                Menus.Add(cloneVm);
                SelectedMenu = cloneVm;
                ShowMacrosPart(MenusTabIndex);
                OnMenuEdited();
                MenusStructureChanged?.Invoke();
            }, () => HasSelectedMenu);

        /// <summary>Record button on the menu host picker: MainWindow runs
        /// the freeform recorder and folds the recorded descriptor onto a
        /// host choice, the Aim Engage record shape.</summary>
        public event EventHandler MenuHostRecordRequested;
        private RelayCommand _menuHostRecordCommand;
        public RelayCommand MenuHostRecordCommand =>
            _menuHostRecordCommand ??= new RelayCommand(() =>
            {
                SelectedMenu?.PrepareRecord(MenuEditorItem.MenuRecordTarget.Host);
                MenuHostRecordRequested?.Invoke(this, EventArgs.Empty);
            });

        /// <summary>Record buttons for the Custom opener's steer axes and
        /// the Click input: same freeform recorder, aimed by parameter
        /// ("CustomX" / "CustomY" / "Click").</summary>
        public CommunityToolkit.Mvvm.Input.RelayCommand<string> MenuRecordTargetCommand =>
            _menuRecordTargetCommand ??= new CommunityToolkit.Mvvm.Input.RelayCommand<string>(p =>
            {
                var menu = SelectedMenu;
                if (menu == null) return;
                if (!Enum.TryParse<MenuEditorItem.MenuRecordTarget>(p, out var target)) return;
                menu.PrepareRecord(target);
                MenuHostRecordRequested?.Invoke(this, EventArgs.Empty);
            });
        private CommunityToolkit.Mvvm.Input.RelayCommand<string> _menuRecordTargetCommand;

        // ═══════════════════════════════════════════════
        //  Audio group (issue #83): per-slot sound output for macro sounds
        // ═══════════════════════════════════════════════

        /// <summary>True when the SELECTED assigned device has a 3.5 mm
        /// headset jack PadForge can drive the hardware volume and route of:
        /// DualSense (0x0CE6) and DualSense Edge (0x0DF2), and a DualShock 4
        /// (0x05C4, 0x09CC) over Bluetooth, which writes its split left and
        /// right headphone bytes from the same Headphone Volume (#528). A
        /// wired second-model DualShock 4 and Sony's USB adapter play through
        /// their own Windows audio endpoints, whose volume Windows keeps, and
        /// a wired first-model pad has no USB audio.</summary>
        public bool SelectedDeviceHasHeadphoneJack
        {
            get
            {
                var sel = SelectedMappedDevice;
                if (sel == null || sel.InstanceGuid == Guid.Empty) return false;
                var ud = PadForge.Common.Input.SettingsManager.FindDeviceByInstanceGuid(sel.InstanceGuid);
                if (ud == null) return false;
                if (ud.VendorId == 0x054C
                    && ((ushort)ud.ProdId == 0x0CE6 || (ushort)ud.ProdId == 0x0DF2))
                    return true;
                return PadForge.Common.Input.AudioPassthroughService.IsBluetoothDs4(
                    (ushort)ud.VendorId, (ushort)ud.ProdId, ud.DevicePath);
            }
        }

        /// <summary>The selected device is a DualSense or a DualSense Edge.
        /// The Output Path tooltip states their firmware's limits, which a
        /// DualShock 4 on the same row does not share: it takes the row
        /// through its own routes (#528, #546).</summary>
        public bool SelectedDeviceIsDualSenseFamily
        {
            get
            {
                var sel = SelectedMappedDevice;
                if (sel == null || sel.InstanceGuid == Guid.Empty) return false;
                var ud = PadForge.Common.Input.SettingsManager.FindDeviceByInstanceGuid(sel.InstanceGuid);
                return ud != null && PadForge.Engine.DualSenseStatusBytes.IsDualSense((ushort)ud.VendorId, (ushort)ud.ProdId);
            }
        }

        /// <summary>The selected device has a route that plays the headphones
        /// and the speaker together, Output Path's "Headphones + Speaker".
        /// The DualSense family does, and so does a DualShock 4 on USB, through
        /// route 2 of feature report 0xE0 (#546). Over Bluetooth a DualShock 4
        /// plays one or the other (target 0x02 or 0x24 in its stream), so the
        /// item is hidden for it there and its index stays in place, which
        /// keeps the stored enum's meaning (#528).</summary>
        public bool SelectedDeviceHasHeadsetAndSpeakerPath
        {
            get
            {
                var sel = SelectedMappedDevice;
                if (sel == null || sel.InstanceGuid == Guid.Empty) return false;
                var ud = PadForge.Common.Input.SettingsManager.FindDeviceByInstanceGuid(sel.InstanceGuid);
                if (ud == null || ud.VendorId != 0x054C) return false;
                return (ushort)ud.ProdId == 0x0CE6 || (ushort)ud.ProdId == 0x0DF2
                    || IsUsbDs4WithAudio(ud);
            }
        }

        /// <summary>A DualShock 4 on USB with audio, a wired second model or a
        /// pad on Sony's adapter, whose route PadForge sets (#546). A peer's
        /// copy of one is not: its owner routes the pad by the owner's own
        /// Output Path, and a choice here would reach nothing.</summary>
        private static bool IsUsbDs4WithAudio(PadForge.Engine.Data.UserDevice ud)
            => (ud.DevicePath ?? "").IndexOf("{00001124", StringComparison.OrdinalIgnoreCase) < 0
               && !PadForge.Common.Input.RemoteLinkOutputRouter.IsPeerPath(ud.DevicePath)
               && PadForge.Common.Input.AudioPassthroughService.Ds4HasAudio((ushort)ud.ProdId, false);

        /// <summary>The selected device's sound can be routed, so the Audio group
        /// shows Output Path: every pad with a headphone jack row, and a
        /// DualShock 4 on USB, whose Headphone Volume Windows keeps (#546).</summary>
        public bool SelectedDeviceHasOutputPath
        {
            get
            {
                if (SelectedDeviceHasHeadphoneJack) return true;
                var sel = SelectedMappedDevice;
                if (sel == null || sel.InstanceGuid == Guid.Empty) return false;
                var ud = PadForge.Common.Input.SettingsManager.FindDeviceByInstanceGuid(sel.InstanceGuid);
                return ud != null && ud.VendorId == 0x054C && IsUsbDs4WithAudio(ud);
            }
        }

        /// <summary>The selected device takes the DS5 audio buffer-length
        /// byte. That byte exists only in the DualSense BLUETOOTH packet 0x11
        /// header (every ResolveAudioBufferLength call site is a BT report
        /// builder), so gating its slider on the headphone-jack rule showed a
        /// control that does nothing on a USB DualSense: same PID, no packet
        /// 0x11. The transport test is the one SelectedDeviceHasDspChain
        /// already uses for the DualShock 4.</summary>
        public bool SelectedDeviceHasDs5AudioBuffer
        {
            get
            {
                var sel = SelectedMappedDevice;
                if (sel == null || sel.InstanceGuid == Guid.Empty) return false;
                var ud = PadForge.Common.Input.SettingsManager.FindDeviceByInstanceGuid(sel.InstanceGuid);
                if (ud == null || ud.VendorId != 0x054C) return false;
                if ((ushort)ud.ProdId != 0x0CE6 && (ushort)ud.ProdId != 0x0DF2) return false;
                return (ud.DevicePath ?? "").IndexOf("{00001124", StringComparison.OrdinalIgnoreCase) >= 0;
            }
        }

        /// <summary>True when PadForge has a path to a speaker on the SELECTED
        /// assigned device over its link (DualSense / Edge, a DualShock 4 on a
        /// link that carries audio, and the Wii and haptic-tone devices). It
        /// does not say whether the device has a speaker: a first-model
        /// DualShock 4 on USB has one and no path from PadForge. The Audio group
        /// is per assigned device by convention. This gates the mirror toggle
        /// and the routing notes, and the line that says there is no path
        /// (Pad_Audio_NoSpeakerRoute).</summary>
        public bool SelectedDeviceHasSpeaker
        {
            get
            {
                var sel = SelectedMappedDevice;
                if (sel == null || sel.InstanceGuid == Guid.Empty) return false;
                var ud = PadForge.Common.Input.SettingsManager.FindDeviceByInstanceGuid(sel.InstanceGuid);
                if (ud == null) return false;
                // Wii Remote built-in speaker (#146): Nintendo VID 0x057E,
                // RVL-CNT-01 (0x0306) / -TR (0x0330).
                if (PadForge.Common.Input.WiiSpeakerService.DeviceHasSpeaker(ud)) return true;
                // Switch HD Rumble / Steam Controller haptic tones (#147):
                // Joy-Con L/R, Switch Pro, the Steam family, and SInput pads (#584).
                if (PadForge.Common.Input.HapticToneService.DeviceHasHaptics(ud)) return true;
                if (ud.VendorId != 0x054C) return false;
                // DS5 family: audio on both transports. DS4: Bluetooth, and USB
                // for the second model and Sony's wireless adapter, which
                // present a USB headset (AudioPassthroughService.Ds4HasAudio).
                if (ud.ProdId is 0x0CE6 or 0x0DF2) return true;
                if (ud.ProdId is 0x05C4 or 0x09CC or 0x0BA0)
                    return PadForge.Common.Input.AudioPassthroughService.Ds4HasAudio((ushort)ud.ProdId,
                        PadForge.Common.Input.AudioPassthroughService.Ds4LinkIsBluetooth(ud));
                return false;
            }
        }

        public bool SelectedDeviceHasNoSpeaker => !SelectedDeviceHasSpeaker;

        /// <summary>The selected device is a Sony pad whose audio rides an
        /// AudioPassthroughService sink, which is the only place the #347
        /// DSP chain (crossfeed, EQ, limiter) runs. The Wii speaker and the
        /// haptic-tone lanes have their own sinks and never see the chain, so
        /// gating its cards on SelectedDeviceHasSpeaker showed three cards
        /// on a Wii Remote or a Joy-Con that did nothing at all. Same shape
        /// as SelectedDeviceHasSpeaker with the two non-Sony arms removed, and
        /// the same DualShock 4 rule.</summary>
        public bool SelectedDeviceHasDspChain
        {
            get
            {
                var sel = SelectedMappedDevice;
                if (sel == null || sel.InstanceGuid == Guid.Empty) return false;
                var ud = PadForge.Common.Input.SettingsManager.FindDeviceByInstanceGuid(sel.InstanceGuid);
                if (ud == null || ud.VendorId != 0x054C) return false;
                if (ud.ProdId is 0x0CE6 or 0x0DF2) return true;
                if (ud.ProdId is 0x05C4 or 0x09CC or 0x0BA0)
                    return PadForge.Common.Input.AudioPassthroughService.Ds4HasAudio((ushort)ud.ProdId,
                        PadForge.Common.Input.AudioPassthroughService.Ds4LinkIsBluetooth(ud));
                return false;
            }
        }

        /// <summary>True when the SELECTED assigned device has actuators
        /// PadForge plays audio on (a HapticToneService family, a Flydigi
        /// Apex 6 Pro included) rather than real speaker audio. Gates the
        /// mirror engage row (#185) and the persona haptics and low-pass
        /// panel. The engage gate exists because a resonant actuator buzzing
        /// with music is intrusive in a way a real speaker is not, so Sony /
        /// Wii speaker devices do not show it.</summary>
        public bool SelectedDeviceHasHapticTones
        {
            get
            {
                var sel = SelectedMappedDevice;
                if (sel == null || sel.InstanceGuid == Guid.Empty) return false;
                var ud = PadForge.Common.Input.SettingsManager.FindDeviceByInstanceGuid(sel.InstanceGuid);
                return ud != null && PadForge.Common.Input.HapticToneService.DeviceHasHaptics(ud);
            }
        }

        /// <summary>True when the SELECTED assigned device reduces what it
        /// plays to one pitch a tick, which is what the high-tone filter
        /// acts on. A Flydigi Apex 6 Pro (#586) and a 2026 Steam Controller
        /// of this PC play the mix as samples, so the filter has nothing to
        /// act on there and is not shown.</summary>
        public bool SelectedDeviceHasToneFilter
        {
            get
            {
                var sel = SelectedMappedDevice;
                if (sel == null || sel.InstanceGuid == Guid.Empty) return false;
                var ud = PadForge.Common.Input.SettingsManager.FindDeviceByInstanceGuid(sel.InstanceGuid);
                return ud != null && PadForge.Common.Input.HapticToneService.DeviceHasHaptics(ud)
                    && !PadForge.Common.Input.HapticToneService.HasSampledGrips(ud)
                    && !PadForge.Common.Input.Flydigi.FlydigiApexService.HasVoiceCoils(ud);
            }
        }

        /// <summary>True when the SELECTED assigned device is a 2026 Steam
        /// Controller of this PC. Gates what is set for its grips alone: the
        /// two cutoffs, Steady Rumble and the strength of trigger effects. A
        /// linked PC's pad gets tones from here, and none of them reaches
        /// it.</summary>
        public bool SelectedDeviceHasSampledGrips
        {
            get
            {
                var sel = SelectedMappedDevice;
                if (sel == null || sel.InstanceGuid == Guid.Empty) return false;
                var ud = PadForge.Common.Input.SettingsManager.FindDeviceByInstanceGuid(sel.InstanceGuid);
                return ud != null && PadForge.Common.Input.HapticToneService.HasSampledGrips(ud);
            }
        }

        /// <summary>Play DualSense Haptics on This Controller, for the
        /// SELECTED assigned device. A 2026 Steam Controller starts with it
        /// on, every other pad with it off.</summary>
        public bool SelectedDevicePlaysHaptics
        {
            get => DeviceConfig.PlaysPersonaHaptics(SelectedDevicePlaysHapticsByDefault);
            set => DeviceConfig.SetPersonaHaptics(value, SelectedDevicePlaysHapticsByDefault);
        }

        private bool SelectedDevicePlaysHapticsByDefault
        {
            get
            {
                var sel = SelectedMappedDevice;
                if (sel == null || sel.InstanceGuid == Guid.Empty) return false;
                var ud = PadForge.Common.Input.SettingsManager.FindDeviceByInstanceGuid(sel.InstanceGuid);
                return ud != null && PadForge.Common.Input.HapticToneService.IsSteamController2026(ud);
            }
        }

        /// <summary>True when the SELECTED assigned device has a touchpad
        /// AND a haptic lane the swipe-tick feature can drive (Steam
        /// Controller family actuators, or a dispatcher-driven Sony pad).
        /// Gates the Touchpad group's Swipe Haptics card (#219) so devices
        /// whose touchpads have no haptics (Precision Touchpads, the
        /// overlay, web controllers) don't show a dead toggle.</summary>
        public bool SelectedDeviceHasTouchpadPulse
        {
            get
            {
                var sel = SelectedMappedDevice;
                if (sel == null || sel.InstanceGuid == Guid.Empty) return false;
                var ud = PadForge.Common.Input.SettingsManager.FindDeviceByInstanceGuid(sel.InstanceGuid);
                return PadForge.Common.Input.TouchpadPulseService.DeviceHasSwipePulse(ud);
            }
        }

        /// <summary>InputChoice projection over the selected device's
        /// AudioMirrorEngageButton + AudioMirrorEngageDeviceGuid pair (#185),
        /// mirroring <see cref="GyroAimEngageSelectedInput"/>: the getter
        /// resolves the matching entry in <see cref="SlotAvailableInputs"/>,
        /// the setter writes both backing strings atomically, and a null
        /// write-back from the ComboBox is ignored because the getter returns
        /// null any time the list has not been rebuilt yet for the newly
        /// selected device. Treating that transient null as a user clear
        /// would silently wipe the saved binding on every device switch.</summary>
        public InputChoice MirrorEngageSelectedInput
        {
            get
            {
                var cfg = DeviceConfig;
                if (cfg == null || string.IsNullOrEmpty(cfg.AudioMirrorEngageButton)) return null;
                return PadForge.Common.MappingDisplayResolver.FindChoiceOnDevice(
                    SlotAvailableInputs, cfg.AudioMirrorEngageButton, cfg.AudioMirrorEngageDeviceGuid);
            }
            set
            {
                if (value == null) return;
                var cfg = DeviceConfig;
                if (cfg == null) return;
                if (MirrorEngageRecording) FireMirrorEngageRecord();
                cfg.AudioMirrorEngageButton = PadForge.Common.Input.InputManager.PressPick(value.Descriptor, value.DeviceGuid);
                cfg.AudioMirrorEngageDeviceGuid = value.DeviceGuid ?? "";
                OnPropertyChanged(nameof(MirrorEngageSelectedInput));
            }
        }

        /// <summary>Re-resolves <see cref="MirrorEngageSelectedInput"/> after
        /// InputService.PopulateAvailableInputs rebuilds the slot's
        /// cross-device input list, the same hook the gyro picker needs.</summary>
        public void OnMirrorEngageSelectedInputRefresh()
            => OnPropertyChanged(nameof(MirrorEngageSelectedInput));

        // ── #185 engage row: record + per-setting resets, the same cluster
        //    every input picker ships (gyro Aim Engage, trigger-route
        //    activators). Record toggles a freeform recorder session handled
        //    by MainWindow; each reset restores one setting's default. ──

        private bool _mirrorEngageRecording;
        /// <summary>Whether the engage-input recorder is listening for the
        /// next physical input. Drives the record button's icon + tooltip
        /// swap, mirroring <see cref="GyroAimEngageRecording"/>.</summary>
        public bool MirrorEngageRecording
        {
            get => _mirrorEngageRecording;
            set
            {
                if (SetProperty(ref _mirrorEngageRecording, value))
                {
                    OnPropertyChanged(nameof(MirrorEngageRecordButtonIcon));
                    OnPropertyChanged(nameof(MirrorEngageRecordButtonText));
                }
            }
        }
        /// <summary>Segoe MDL2 glyph: Stop while recording, Record while
        /// idle. Same literals as the gyro twin.</summary>
        public string MirrorEngageRecordButtonIcon => _mirrorEngageRecording ? "" : "";
        /// <summary>Localized tooltip for the record button.</summary>
        public string MirrorEngageRecordButtonText => _mirrorEngageRecording
            ? Strings.Instance.Common_Recording
            : Strings.Instance.Common_Record;

        /// <summary>Fires when the user clicks the Record button next to the
        /// engage-input picker. MainWindow starts or cancels a freeform
        /// recorder session, matching the Aim Engage pattern.</summary>
        public event EventHandler MirrorEngageRecordRequested;
        public void FireMirrorEngageRecord() => MirrorEngageRecordRequested?.Invoke(this, EventArgs.Empty);

        private RelayCommand _mirrorEngageRecordCommand;
        public RelayCommand MirrorEngageRecordCommand =>
            _mirrorEngageRecordCommand ??= new RelayCommand(FireMirrorEngageRecord);

        private RelayCommand _resetMirrorEngageModeCommand;
        public RelayCommand ResetMirrorEngageModeCommand =>
            _resetMirrorEngageModeCommand ??= new RelayCommand(() =>
            {
                if (DeviceConfig != null) DeviceConfig.AudioMirrorEngageMode = "Always";
            });

        private RelayCommand _resetMirrorEngageInputCommand;
        /// <summary>The sanctioned clear path for the engage input (the
        /// picker's null-writeback guard exists because of it).</summary>
        public RelayCommand ResetMirrorEngageInputCommand =>
            _resetMirrorEngageInputCommand ??= new RelayCommand(() =>
            {
                if (DeviceConfig == null) return;
                if (MirrorEngageRecording) FireMirrorEngageRecord();
                DeviceConfig.AudioMirrorEngageButton = string.Empty;
                DeviceConfig.AudioMirrorEngageDeviceGuid = string.Empty;
                OnPropertyChanged(nameof(MirrorEngageSelectedInput));
            });

        private RelayCommand _resetMirrorEngageReleaseMsCommand;
        public RelayCommand ResetMirrorEngageReleaseMsCommand =>
            _resetMirrorEngageReleaseMsCommand ??= new RelayCommand(() =>
            {
                if (DeviceConfig != null) DeviceConfig.AudioMirrorEngageReleaseMs = 500;
            });

        private RelayCommand _resetToneFilterModeCommand;
        public RelayCommand ResetToneFilterModeCommand =>
            _resetToneFilterModeCommand ??= new RelayCommand(() =>
            {
                if (DeviceConfig != null) DeviceConfig.AudioToneFilterMode = "Off";
            });

        private RelayCommand _resetPersonaHapticsCommand;
        public RelayCommand ResetPersonaHapticsCommand =>
            _resetPersonaHapticsCommand ??= new RelayCommand(() =>
            {
                if (DeviceConfig == null) return;
                DeviceConfig.AudioPersonaHapticsEnabled = false;
                DeviceConfig.AudioPersonaHapticsOff = false;
            });

        private RelayCommand _resetPersonaHapticsGainCommand;
        public RelayCommand ResetPersonaHapticsGainCommand =>
            _resetPersonaHapticsGainCommand ??= new RelayCommand(() =>
            {
                if (DeviceConfig != null) DeviceConfig.AudioPersonaHapticsGain = 100;
            });

        private RelayCommand _resetTritonLowPassCommand;
        public RelayCommand ResetTritonLowPassCommand =>
            _resetTritonLowPassCommand ??= new RelayCommand(() =>
            {
                if (DeviceConfig != null) DeviceConfig.AudioTritonLowPassHz = 250;
            });

        private RelayCommand _resetToneLimitHzCommand;
        public RelayCommand ResetToneLimitHzCommand =>
            _resetToneLimitHzCommand ??= new RelayCommand(() =>
            {
                if (DeviceConfig != null) DeviceConfig.AudioToneLimitHz = 800;
            });

        private RelayCommand _resetMirrorSourceCommand;
        /// <summary>Clears the mirror source back to the system default
        /// endpoint (Id ""), the same value the Sound Output "Reset All"
        /// path writes.</summary>
        public RelayCommand ResetMirrorSourceCommand =>
            _resetMirrorSourceCommand ??= new RelayCommand(() => SelectedMirrorSourceId = string.Empty);

        private int _irSensorBarPos;
        /// <summary>Sensor-bar position for the IR pointer (issue #146): 0 =
        /// centered, 1 = above the screen, 2 = below. Per (device, slot) on
        /// PadSetting like every other pad-page tunable, so two virtual
        /// controllers sharing one remote keep independent pointer feel. Read
        /// at runtime through SourceCoercion.IrTuningProvider.</summary>
        public int IrSensorBarPos
        {
            get => _irSensorBarPos;
            set => SetProperty(ref _irSensorBarPos, Math.Clamp(value, 0, 2));
        }

        private int _irSensorBarCompPercent;
        /// <summary>Sensor-bar vertical-offset magnitude, shown as 0..50 percent
        /// of the pointer range and stored as 0..0.5 on
        /// <see cref="PadSetting.IrSensorBarComp"/> (issue #146).</summary>
        public int IrSensorBarCompPercent
        {
            get => _irSensorBarCompPercent;
            set => SetProperty(ref _irSensorBarCompPercent, Math.Clamp(value, 0, 50));
        }

        private int _irSmoothingPercent;
        /// <summary>IR pointer smoothing, shown as 0..100 percent and stored as
        /// 0..1 on <see cref="PadSetting.IrSmoothing"/> (issue #146).</summary>
        public int IrSmoothingPercent
        {
            get => _irSmoothingPercent;
            set => SetProperty(ref _irSmoothingPercent, Math.Clamp(value, 0, 100));
        }

        private string _pointerMode = "Mouse";
        /// <summary>Wii pointer mode (issue #203): "Mouse", "FpsMouse",
        /// "Mouse43", "Mouse169". Per (device, slot) on
        /// <see cref="PadSetting.PointerMode"/>. Shapes the cursor drive
        /// only; "IR Pointer X/Y" mapping sources stay raw.</summary>
        public string PointerMode
        {
            get => _pointerMode;
            set => SetProperty(ref _pointerMode, string.IsNullOrEmpty(value) ? "Mouse" : value);
        }

        private int _pointerFpsSpeed = 35;
        /// <summary>FPS Mouse speed (issue #203), the lineage's fpsmouse
        /// speed knob. 35 default, clamped 5..100.</summary>
        public int PointerFpsSpeed
        {
            get => _pointerFpsSpeed;
            set => SetProperty(ref _pointerFpsSpeed, Math.Clamp(value, 5, 100));
        }

        private string _model3DAppearances = "";
        /// <summary>3D preview colorway per model family, comma-joined
        /// "Family=AppearanceId" pairs saved with the slot, so each
        /// virtual controller keeps its own appearance per family. Cosmetic
        /// only.</summary>
        public string Model3DAppearances
        {
            get => _model3DAppearances;
            set => SetProperty(ref _model3DAppearances, value ?? "");
        }

        /// <summary>Selected appearance id for a model family, or null when
        /// unset (the model's default applies).</summary>
        public string GetModelAppearance(string family) => ModelAppearanceIn(_model3DAppearances, family);

        /// <summary>The finish chosen for a family of art in a controller's
        /// stored finishes ("family=finish,family=finish"), or null when
        /// they name none for it. A profile's card reads a stored
        /// controller's finish with it, as the controller's page reads its
        /// own.</summary>
        internal static string ModelAppearanceIn(string appearances, string family)
        {
            if (string.IsNullOrEmpty(appearances) || family == null) return null;
            foreach (var pair in appearances.Split(',', StringSplitOptions.RemoveEmptyEntries))
            {
                int eq = pair.IndexOf('=');
                if (eq > 0 && IsFamily(pair, eq, family))
                    return AppearanceFromList(pair.Substring(eq + 1).Trim());
            }
            return null;
        }

        /// <summary>A controller's stored finishes without the shell files of
        /// the user's: what a profile file for others says. Such a finish is
        /// the file's path on this PC.</summary>
        internal static string WithoutUserShells(string appearances)
        {
            if (string.IsNullOrEmpty(appearances) || !appearances.Contains(Common.Shells.ShellCatalog.FilePrefix, StringComparison.OrdinalIgnoreCase)) return appearances;
            var kept = new List<string>();
            foreach (var pair in appearances.Split(',', StringSplitOptions.RemoveEmptyEntries))
                if (!Common.Shells.ShellCatalog.IsUserId(pair.Substring(pair.IndexOf('=') + 1).Trim())) kept.Add(pair);
            return string.Join(",", kept);
        }

        /// <summary>An appearance id as the list holds it. A user's shell is
        /// named by its path, which may hold the comma that parts the list's
        /// pairs, so a comma is written as %2C, and a percent sign as %25.
        /// No other id holds either.</summary>
        private static string AppearanceForList(string id)
            => id?.Replace("%", "%25", StringComparison.Ordinal).Replace(",", "%2C", StringComparison.Ordinal);

        private static string AppearanceFromList(string stored)
            => stored.Contains('%') ? stored.Replace("%2C", ",", StringComparison.OrdinalIgnoreCase).Replace("%25", "%", StringComparison.Ordinal) : stored;

        /// <summary>Whether a stored pair is a family's. The 2D and the 3D
        /// art spell the Xbox 360 differently, and it is one
        /// controller.</summary>
        private static bool IsFamily(string pair, int nameEnd, string family)
            => pair.AsSpan(0, nameEnd).Trim().Equals(family, StringComparison.OrdinalIgnoreCase);

        /// <summary>Picks a family's appearance for this slot. None, or an
        /// empty id, gives the family its first look again.</summary>
        public void SetModelAppearance(string family, string appearanceId)
        {
            appearanceId = AppearanceForList(appearanceId);
            string own = string.IsNullOrEmpty(appearanceId) ? null : $"{family}={appearanceId}";
            var pairs = new List<string>();
            foreach (var pair in _model3DAppearances.Split(',', StringSplitOptions.RemoveEmptyEntries))
            {
                int eq = pair.IndexOf('=');
                if (eq <= 0 || !IsFamily(pair, eq, family))
                {
                    pairs.Add(pair);
                    continue;
                }
                if (own != null) pairs.Add(own);
                own = null;
            }
            if (own != null) pairs.Add(own);
            Model3DAppearances = string.Join(",", pairs);
        }

        private RelayCommand _resetPointerModeCommand;
        public RelayCommand ResetPointerModeCommand =>
            _resetPointerModeCommand ??= new RelayCommand(() => PointerMode = "Mouse");

        private RelayCommand _resetPointerFpsSpeedCommand;
        public RelayCommand ResetPointerFpsSpeedCommand =>
            _resetPointerFpsSpeedCommand ??= new RelayCommand(() => PointerFpsSpeed = 35);

        private RelayCommand _resetIrSensorBarPosCommand;
        public RelayCommand ResetIrSensorBarPosCommand =>
            _resetIrSensorBarPosCommand ??= new RelayCommand(() => IrSensorBarPos = 0);

        private RelayCommand _resetIrSensorBarCompCommand;
        public RelayCommand ResetIrSensorBarCompCommand =>
            _resetIrSensorBarCompCommand ??= new RelayCommand(() => IrSensorBarCompPercent = 0);

        private RelayCommand _resetIrSmoothingCommand;
        public RelayCommand ResetIrSmoothingCommand =>
            _resetIrSmoothingCommand ??= new RelayCommand(() => IrSmoothingPercent = 0);

        /// <summary>The IR Pointer card's Reset All (the sections pass of
        /// #574): its mode and the mode's speed, which it shows first, and
        /// its tuning under More, whose #146 tunables all default to zero
        /// (IrTunables_DefaultToZero).</summary>
        private RelayCommand _resetIrPointerCardCommand;
        public RelayCommand ResetIrPointerCardCommand =>
            _resetIrPointerCardCommand ??= new RelayCommand(() =>
            {
                PointerMode = "Mouse";
                PointerFpsSpeed = 35;
                IrSensorBarPos = 0;
                IrSensorBarCompPercent = 0;
                IrSmoothingPercent = 0;
            });

        private RelayCommand _resetAudioMirrorCommand;
        /// <summary>Per-row reset for the system-audio mirror toggle. The
        /// Audio card's Reset All already covers it; this is the row
        /// affordance every setting row carries.</summary>
        public RelayCommand ResetAudioMirrorCommand =>
            _resetAudioMirrorCommand ??= new RelayCommand(() =>
            {
                if (DeviceConfig != null) DeviceConfig.AudioPassthroughEnabled = false;
            });

        /// <summary>A render endpoint the mirror can capture; Id "" = the
        /// system default device.
        ///
        /// <para>One entry in an audio endpoint picker. Observable because
        /// the refresh below RETAINS the instance on purpose (rebuilding the
        /// list drops the ComboBox's selected item and WPF clears the
        /// selection), so a caption change has to reach the binding through
        /// the object rather than through the collection.</para></summary>
        public sealed class MirrorSourceOption : ObservableObject
        {
            public string Id { get; set; }

            private string _name;
            public string Name
            {
                get => _name;
                set => SetProperty(ref _name, value);
            }
        }

        public System.Collections.ObjectModel.ObservableCollection<MirrorSourceOption> MirrorSourceOptions { get; } = new();

        private bool _refreshingMirrorSources;

        /// <summary>Repopulates <see cref="MirrorSourceOptions"/> from the
        /// active render endpoints. Guarded: rebuilding the ItemsSource makes
        /// WPF write a transient null through SelectedValue (the Aim Engage
        /// picker documents the same hazard), so config writes are suppressed
        /// while the list is swapped.</summary>
        public void RefreshMirrorSources()
        {
            _refreshingMirrorSources = true;
            try
            {
                string current = DeviceConfig?.AudioMirrorSourceId ?? string.Empty;
                var desired = new System.Collections.Generic.List<MirrorSourceOption>
                {
                    new MirrorSourceOption { Id = string.Empty, Name = Strings.Instance.Pad_Audio_SystemDefault },
                };
                try
                {
                    using var en = new NAudio.CoreAudioApi.MMDeviceEnumerator();
                    foreach (var dev in en.EnumerateAudioEndPoints(
                        NAudio.CoreAudioApi.DataFlow.Render, NAudio.CoreAudioApi.DeviceState.Active))
                    {
                        using (dev)
                            desired.Add(new MirrorSourceOption { Id = dev.ID, Name = dev.FriendlyName });
                    }
                }
                catch { }
                if (!string.IsNullOrEmpty(current)
                    && !desired.Any(o => o.Id == current))
                    desired.Add(new MirrorSourceOption { Id = current, Name = Strings.Instance.Pad_Audio_SourceUnavailable });

                // Diff-sync in place — never Clear(). Rebuilding the list
                // removes the ComboBox's selected item instance, and WPF
                // clears the selection even when the rebuilt list carries
                // the same Id; opening and closing the dropdown (which
                // refreshes via DropDownOpened) blanked the field. Items
                // whose Id survives keep their instance, so the selection
                // rides through untouched.
                for (int i = 0; i < desired.Count; i++)
                {
                    int j = -1;
                    for (int k = i; k < MirrorSourceOptions.Count; k++)
                        if (MirrorSourceOptions[k].Id == desired[i].Id) { j = k; break; }
                    if (j < 0) MirrorSourceOptions.Insert(i, desired[i]);
                    else
                    {
                        // Take the fresh caption with the retained instance.
                        // Keeping the instance is deliberate, keeping its old
                        // NAME was not: an endpoint that came back still read
                        // "unavailable", a renamed one kept its old name, and
                        // the system-default row kept the previous culture's
                        // word for it.
                        MirrorSourceOptions[j].Name = desired[i].Name;
                        if (j != i) MirrorSourceOptions.Move(j, i);
                    }
                }
                while (MirrorSourceOptions.Count > desired.Count)
                    MirrorSourceOptions.RemoveAt(MirrorSourceOptions.Count - 1);

                OnPropertyChanged(nameof(SelectedMirrorSourceId));
            }
            finally { _refreshingMirrorSources = false; }
        }

        /// <summary>ComboBox-facing proxy over
        /// DeviceConfig.AudioMirrorSourceId that ignores the transient
        /// null write-back during ItemsSource rebuilds.</summary>
        public string SelectedMirrorSourceId
        {
            get => DeviceConfig?.AudioMirrorSourceId ?? string.Empty;
            set
            {
                if (_refreshingMirrorSources || value == null) return;
                if (DeviceConfig == null) return;
                if (DeviceConfig.AudioMirrorSourceId == value) return;
                DeviceConfig.AudioMirrorSourceId = value;
                OnPropertyChanged(nameof(SelectedMirrorSourceId));
            }
        }

        private int _soundMasterVolume = 100;
        /// <summary>Per-pad master volume for macro sounds (0-100),
        /// multiplied with each action's own volume. Live sounds retune.</summary>
        public int SoundMasterVolume
        {
            get => _soundMasterVolume;
            set
            {
                int v = Math.Clamp(value, 0, 100);
                if (SetProperty(ref _soundMasterVolume, v))
                {
                    PadForge.Common.Input.SoundMacroService.SetSlotVolume(PadIndex, v);
                    PadForge.Common.Input.UserEffectsDispatcher.NotifySoundRoutingChanged(PadIndex);
                    // Persisted in AppSettings.SlotSoundVolumes; without the
                    // dirty mark a volume-only change skips the close-time
                    // save (OnClosing gates on IsDirty).
                    ConfigItemDirtyCallback?.Invoke();
                }
            }
        }

        /// <summary>This pad's macros that play a sound, the Sound Macros
        /// fold's list. Raised when the Audio group comes on the page, when a
        /// macro comes or goes, and when a macro's steps or a step's type
        /// change: a profile switch replaces the macros while the section
        /// can be showing.</summary>
        public System.Collections.Generic.List<MacroItem> SoundMacros =>
            Macros.Where(m => m.Actions.Any(a => a.Type == MacroActionType.PlaySound)).ToList();

        public bool HasNoSoundMacros => SoundMacros.Count == 0;

        private void OnMacrosChanged(object sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e)
        {
            if (e.OldItems != null)
                foreach (MacroItem macro in e.OldItems) WatchSteps(macro, false);
            if (e.NewItems != null)
                foreach (MacroItem macro in e.NewItems) WatchSteps(macro, true);
            RaiseSoundMacros();
        }

        /// <summary>Follows a macro's steps, or stops following them. A
        /// reset of the list names no old items, and a macro it took away
        /// changes no more, so what it still holds raises nothing.</summary>
        private void WatchSteps(MacroItem macro, bool on)
        {
            if (macro == null) return;
            macro.Actions.CollectionChanged -= OnMacroStepsChanged;
            foreach (var step in macro.Actions) step.PropertyChanged -= OnMacroStepChanged;
            if (!on) return;
            macro.Actions.CollectionChanged += OnMacroStepsChanged;
            foreach (var step in macro.Actions) WatchStep(step);
        }

        /// <summary>Follows one step, and hands it this slot's menus for Open
        /// Menu (#630).</summary>
        private void WatchStep(MacroAction step)
        {
            step.PropertyChanged -= OnMacroStepChanged;
            step.PropertyChanged += OnMacroStepChanged;
            step.MenusProvider = SlotMenus;
        }

        private void OnMacroStepsChanged(object sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e)
        {
            if (e.OldItems != null)
                foreach (MacroAction step in e.OldItems) step.PropertyChanged -= OnMacroStepChanged;
            if (e.NewItems != null)
                foreach (MacroAction step in e.NewItems) WatchStep(step);
            RaiseSoundMacros();
        }

        private void OnMacroStepChanged(object sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(MacroAction.Type)) RaiseSoundMacros();
        }

        private void RaiseSoundMacros()
        {
            OnPropertyChanged(nameof(SoundMacros));
            OnPropertyChanged(nameof(HasNoSoundMacros));
        }

        private RelayCommand _soundTestCommand;
        public RelayCommand SoundTestCommand =>
            _soundTestCommand ??= new RelayCommand(
                () =>
                {
                    var dev = SelectedMappedDevice?.InstanceGuid ?? Guid.Empty;
                    // Haptic devices play ONLY the direct fixed-tone (no beep injected,
                    // so the reducer never sees it -> no detection garble, no bleed into
                    // a following macro). Speaker-only devices (no haptic sink, returns
                    // false) demo through the audio beep.
                    if (!PadForge.Common.Input.HapticToneService.TriggerTestTone(dev))
                        PadForge.Common.Input.SoundMacroService.PlayTestBeep(PadIndex, dev);
                },
                () => HasSelectedDevice);

        private RelayCommand _soundStopAllCommand;
        public RelayCommand SoundStopAllCommand =>
            _soundStopAllCommand ??= new RelayCommand(
                () => PadForge.Common.Input.SoundMacroService.StopSlot(PadIndex));

        private RelayCommand _resetSoundMasterVolumeCommand;
        public RelayCommand ResetSoundMasterVolumeCommand =>
            _resetSoundMasterVolumeCommand ??= new RelayCommand(() => SoundMasterVolume = 100);

        private RelayCommand _resetSoundOutputAllCommand;
        /// <summary>Resets the Sound Output card for the selected device, the
        /// WHOLE card: mirror off, mirror source back to system default, master
        /// volume to 100%, the #185 engage gate back to Always with its
        /// defaults, the #202 tone filter back to Off / 800 Hz, the #271
        /// persona haptics as the pad starts with them at 100%, both cutoffs
        /// of a 2026 Steam Controller, the #314 Bluetooth audio buffer back
        /// to its default, headphone volume and output path, and the whole
        /// #347 DSP chain (crossfeed off with the custom knobs at bs2b's
        /// defaults, EQ off with no bands and no preamp, limiter on at 98%).
        ///
        /// <para>A reset-all that skips rows it does not know about is the
        /// defect the "Clear All resets the ENTIRE row surface" rule exists
        /// to forbid. The 4.3.2 docs sweep caught this one skipping eight rows
        /// across three features that had each landed after it was written.
        /// The EQ rows are cleared through ClearEqBandsCommand so the grid and
        /// the config agree.</para></summary>
        public RelayCommand ResetSoundOutputAllCommand =>
            _resetSoundOutputAllCommand ??= new RelayCommand(() =>
            {
                SoundMasterVolume = 100;
                if (MirrorEngageRecording) FireMirrorEngageRecord();
                if (DeviceConfig != null)
                {
                    DeviceConfig.AudioPassthroughEnabled = false;
                    SelectedMirrorSourceId = string.Empty;
                    DeviceConfig.AudioMirrorEngageMode = "Always";
                    DeviceConfig.AudioMirrorEngageDeviceGuid = string.Empty;
                    DeviceConfig.AudioMirrorEngageButton = string.Empty;
                    DeviceConfig.AudioMirrorEngageReleaseMs = 500;
                    DeviceConfig.AudioToneFilterMode = "Off";
                    DeviceConfig.AudioToneLimitHz = 800;
                    ResetPersonaHapticsCommand.Execute(null);
                    DeviceConfig.AudioPersonaHapticsGain = 100;
                    DeviceConfig.ResetHapticsTopCommand.Execute(null);
                    DeviceConfig.AudioTritonLowPassHz = 250;
                    DeviceConfig.Ds5AudioBufferLength = PadForge.Common.Input.AudioPassthroughService.Ds5AudioBufferLengthDefault;
                    DeviceConfig.HeadphoneVolume = 100;
                    DeviceConfig.AudioOutputPath = AudioOutputPath.Automatic;
                    // The DSP chain (#347). Bands through the command that
                    // owns the grid, then the scalars.
                    ClearEqBandsCommand.Execute(null);
                    DeviceConfig.AudioEqEnabled = false;
                    DeviceConfig.AudioEqPreampDb = 0;
                    DeviceConfig.AudioCrossfeedLevel = 0;
                    DeviceConfig.AudioCrossfeedCutHz = 700;
                    DeviceConfig.AudioCrossfeedFeedDb = 4.5d;
                    DeviceConfig.AudioLimiterEnabled = true;
                    DeviceConfig.AudioLimiterCeiling = 98;
                    OnPropertyChanged(nameof(MirrorEngageSelectedInput));
                }
            });

        private RelayCommand _addSoundMacroCommand;
        /// <summary>Creates a macro pre-loaded with a Play Sound action and
        /// jumps to the macro editor to finish it (trigger + file), the
        /// "best of both worlds" flow: the Audio group is the hub, and the
        /// macro editor in Macros &amp; Menus does the rest.</summary>
        public RelayCommand AddSoundMacroCommand =>
            _addSoundMacroCommand ??= new RelayCommand(() =>
            {
                var macro = new MacroItem
                {
                    PadIndex = PadIndex,
                    Name = string.Format(Strings.Instance.Pad_Audio_SoundMacroName_Format, Macros.Count + 1),
                    ButtonStyle = MacroButtonNames.DeriveStyle(_outputType, _profileId),
                    RawProfileId = SlotRawProfileId,
                    CarriesPressure = SlotCarriesPressure
                };
                macro.Actions.Add(new MacroAction { Type = MacroActionType.PlaySound, CarriesPressure = macro.CarriesPressure });
                Macros.Add(macro);
                SelectedMacro = macro;
                SelectedConfigTab = 1; // the macros in Macros & Menus
            });

        /// <summary>Jump to the macro editor with the clicked sound macro selected.</summary>
        public void OpenSoundMacro(MacroItem macro)
        {
            if (macro == null) return;
            SelectedMacro = macro;
            SelectedConfigTab = 1;
        }

        /// <summary>The slot's profile slug when it letters Extended button
        /// labels (#215): the ProfileId on Extended slots, null elsewhere.
        /// Xbox / PlayStation lettering keys on ButtonStyle alone.</summary>
        private string SlotRawProfileId =>
            _outputType is VirtualControllerType.Extended
                or VirtualControllerType.Nintendo
                ? _profileId : null;

        /// <summary>True when the slot's preset sends button pressure, either
        /// DualShock 3 preset, the rule the pressure mapping rows
        /// follow. The macro editor offers the pressure targets then (#530).</summary>
        private bool SlotCarriesPressure =>
            _outputType == VirtualControllerType.PlayStation
            && PadForge.Common.Input.HMaestroProfileCatalog.ReportCarriesPressure(_profileId);

        /// <summary>
        /// Syncs macro button display style to all macros when the output
        /// controller type (or an Extended slot's profile, #215) changes.
        /// </summary>
        private void SyncMacroButtonStyle()
        {
            var style = MacroButtonNames.DeriveStyle(_outputType, _profileId);
            int btnCount = (_outputType is VirtualControllerType.Extended
                or VirtualControllerType.Nintendo
                ? _extendedConfig?.ButtonCount : null) ?? 11;
            string letteredProfile = SlotRawProfileId;
            bool carriesPressure = SlotCarriesPressure;
            foreach (var macro in Macros)
            {
                macro.ButtonStyle = style;
                macro.CustomButtonCount = btnCount;
                macro.RawProfileId = letteredProfile;
                macro.CarriesPressure = carriesPressure;
                foreach (var action in macro.Actions)
                    action.CustomButtonCount = btnCount;
            }
            // The menu editor's cell pickers follow the same lettering.
            foreach (var menu in Menus)
                ApplyMenuButtonStyle(menu);
        }

        /// <summary>Stamps the slot's context onto a menu editor item: the
        /// same button-lettering derivation and Extended button count the
        /// macro editor uses (see <see cref="SyncMacroButtonStyle"/>).
        /// The opener picker itself is device-agnostic (the mapping
        /// table's "(Any device)" convention) and needs no slot caps.</summary>
        private void ApplyMenuButtonStyle(MenuEditorItem vm)
        {
            vm.ButtonStyle = MacroButtonNames.DeriveStyle(_outputType, _profileId);
            vm.RawButtonCount =
                (_outputType is VirtualControllerType.Extended
                 or VirtualControllerType.Nintendo
                 ? _extendedConfig?.ButtonCount : null) ?? 11;
            vm.RawProfileId = SlotRawProfileId;
            // MIDI / Keyboard-Mouse outputs cannot press controller
            // buttons: their cells' binding-kind list omits the choice
            // entirely instead of offering it plus a warning.
            vm.SupportsControllerButtons = _outputType
                is VirtualControllerType.Xbox
                or VirtualControllerType.PlayStation
                or VirtualControllerType.Nintendo
                or VirtualControllerType.Extended;
            vm.DescriptorDisplayProvider = ResolveInputDisplayName;
            vm.InputChoicesProvider = () => SlotAvailableInputs;
            // A keyboard menu (#566) types through Windows Input, a Keyboard +
            // Mouse slot's keyboard, or a HIDMaestro keyboard of its own.
            vm.KbmSlotsProvider = KbmSlotChoices;
            vm.RowBoundProvider = IsMenuItemRowBound;
            // #630 Open Menu cells: the cell editor's Menu picker lists the
            // slot's other menus, live.
            vm.MenusProvider = SlotMenus;
            vm.StructureChanged = () => MenusStructureChanged?.Invoke();
            vm.RuntimeEdit = edit => InputService.TryEditMenuConfiguration(PadIndex, edit, vm.Entry.MenuId);
            // #413 layer gate: the menu's picker mirrors this slot's layer
            // choices (Any Layer, Base, every named layer, every cycle stop)
            // and adds its own marked entry for a mask not among them.
            vm.LayerChoicesProvider = () => MacroLayerChoices;
            vm.RefreshLayerChoices();
            // #390 macro cells: the cell editor's Macro picker lists this
            // slot's macros, live.
            vm.MacroNamesProvider = () =>
            {
                var names = new System.Collections.Generic.List<string>(Macros.Count);
                foreach (var m in Macros)
                    if (m != null && !string.IsNullOrEmpty(m.Name)) names.Add(m.Name);
                return names;
            };
        }

        /// <summary>#390 macro cells: a macro rename retags every menu
        /// cell on this slot that referenced the old name, the
        /// RetagMacrosEverywhere discipline applied to this reference.
        /// Subscribed once per pad VM to the static
        /// <see cref="MacroItem.Renamed"/> hook, which holds it weakly.
        /// Runs on the UI thread like every other
        /// editor mutation. The match is case-insensitive, the menu
        /// runtime's own comparer: a cell the runtime resolved to this
        /// macro under the old name must follow it to the new one.</summary>
        private void OnMacroRenamed(MacroItem macro, string oldName, string newName)
        {
            if (macro == null || macro.PadIndex != PadIndex) return;
            if (string.IsNullOrEmpty(oldName) || string.IsNullOrEmpty(newName)) return;
            var menus = SlotMenuSet?.Menus;
            if (menus == null) return;
            bool retagged = false;
            foreach (var def in menus)
            {
                if (def?.Items == null) continue;
                foreach (var it in def.Items)
                    if (it != null && string.Equals(it.MacroName, oldName, StringComparison.OrdinalIgnoreCase))
                    {
                        it.MacroName = newName;
                        retagged = true;
                    }
            }
            if (retagged)
            {
                foreach (var menu in Menus)
                    menu?.RefreshCellsAfterExternalEdit();
                ConfigItemDirtyCallback?.Invoke();
            }
        }

        /// <summary>True when a Mappings row source or a macro trigger on
        /// this slot reads "Menu {menuId} Item {itemIndex}". Workshop
        /// imports bind cells through rows instead of the cell's direct
        /// binding, and the cell editor must not show "None" while those
        /// rows fire (audit 2026-07-16 C12). Same unlocked UI-thread read
        /// of the slot's MappingSet as SlotMenuSet.</summary>
        internal bool IsMenuItemRowBound(int menuId, int itemIndex)
        {
            var rows = SlotMenuSet?.Rows;
            if (rows != null)
            {
                foreach (var row in rows)
                {
                    var sources = row?.Sources;
                    if (sources == null) continue;
                    foreach (var src in sources)
                        if (src != null
                            && PadForge.Engine.Common.Mapping.SourceCoercion.TryParseMenuItem(
                                src.Descriptor, out int m, out int k)
                            && m == menuId && k == itemIndex)
                            return true;
                }
            }
            foreach (var macro in Macros)
            {
                if (macro == null) continue;
                foreach (var entry in macro.GetTriggerInputEntries())
                    if (entry != null
                        && PadForge.Engine.Common.Mapping.SourceCoercion.TryParseMenuItem(
                            entry.SourceDescriptor, out int m, out int k)
                        && m == menuId && k == itemIndex)
                        return true;
            }
            return false;
        }

        /// <summary>Re-raises every menu editor's Custom steer / Click
        /// dropdowns after the slot's picker list repopulates. Called by
        /// PopulateAvailableInputs beside the other per-feature selected-
        /// input refreshers.</summary>
        public void RefreshMenuInputChoices()
        {
            foreach (var menu in Menus)
                menu.RefreshInputChoices();
        }

        /// <summary>Friendly name for a recorded raw descriptor: the
        /// slot's picker choice when one matches, the raw descriptor
        /// otherwise (a device family the picker does not list).</summary>
        private string ResolveInputDisplayName(string descriptor)
        {
            if (string.IsNullOrEmpty(descriptor)) return descriptor;
            foreach (var c in SlotAvailableInputs)
                if (c != null && string.Equals(c.Descriptor, descriptor, StringComparison.Ordinal))
                    return c.DisplayName;
            return descriptor;
        }

        // ═══════════════════════════════════════════════
        //  Bass Shakers group (issue #236, rumble to audio)
        // ═══════════════════════════════════════════════

        // The config lives on the slot's MappingSet (RumbleAudio), the
        // same lifetime as the mapping rows, macros, and menus. Every
        // setter writes the DTO in place, marks the settings dirty (the
        // menu editor's OnMenuEdited shape), and nudges the renderer off
        // the UI thread so edits apply while the tone plays.

        /// <summary>Tab number of the Bass Shakers group (#236).</summary>
        public const int BassShakersTabIndex = 16;

        /// <summary>Tab number of the output cards under the Mappings picture (#270 follow-up:
        /// SOCD + Keep Controller Awake moved off the Mappings tab).</summary>
        public const int OutputTabIndex = 17;

        /// <summary>Slot-type gate for the output cards. SOCD covers the
        /// gamepad and raw-surface types, its KBM twin covers
        /// KeyboardMouse, and Keep Awake covers the gamepad types, so
        /// only MIDI and VR have no output-behavior surface at all.</summary>
        public bool OutputTabVisible => _outputType is not (VirtualControllerType.Midi or VirtualControllerType.Vr);

        /// <summary>Slot-type gate for the Bass Shakers group. The feature
        /// decodes the game feedback the virtual controller RECEIVES,
        /// so every output path with a feedback surface shows it: Xbox
        /// and Sony motor lanes plus the PID force feedback lane on
        /// Extended slots (the sim-racing wheels that filed #234).
        /// Extended without force feedback, Keyboard and Mouse, and
        /// MIDI have no feedback surface and hide the tab. Never a
        /// physical-device capability gate.</summary>
        public bool RumbleAudioTabVisible
        {
            get
            {
                if (_outputType is VirtualControllerType.Xbox
                    or VirtualControllerType.PlayStation
                    // Nintendo: HM v1.3.18 decodes the virtual Switch
                    // Pro's rumble outputs onto the OutputDecoded lane
                    // (HM#33), so the slot has a real feedback source.
                    or VirtualControllerType.Nintendo)
                    return true;
                if (_outputType != VirtualControllerType.Extended)
                    return false;
                // Mirrors the wire truth Step 5 builds: on a report made from
                // the counts the force feedback switch decides. On the
                // preset's own report its descriptor does, and most presets
                // ship without a PID block.
                var profile = PadForge.Common.Input.HMaestroProfileCatalog
                    .GetProfileById(ProfileId);
                if (ExtendedConfig is { } cfg && cfg.SendsPlainReport(profile))
                    return cfg.ForceFeedbackEnabled;
                // The Deck persona decodes its vendor feature writes straight
                // into the slot's feedback pack, so it has a real source with
                // no PID block on the wire for this gate to find. Hiding the
                // tab there hid a working feature. The other Valve profiles
                // have no such decode, so they stay on the descriptor test.
                if (PadForge.Common.Input.HMaestroVirtualController
                        .DecodesFeedbackWithoutPidBlock(ProfileId))
                    return true;
                return PadForge.Common.Input.HMaestroVirtualController
                    .DescriptorHasPidFfbBlock(profile?.DescriptorHex);
            }
        }

        /// <summary>Re-evaluates the Bass Shakers group gate and evicts a
        /// now-hidden selection back to the first tab. Call from every
        /// seam that changes the gate's inputs: the force feedback
        /// checkbox, the Customize toggle, and an uncustomized profile
        /// switch.</summary>
        private void RefreshRumbleAudioTabGate()
        {
            OnPropertyChanged(nameof(RumbleAudioTabVisible));
            if (!RumbleAudioTabVisible
                && SelectedConfigTab == BassShakersTabIndex)
                SelectedConfigTab = 0;
        }

        /// <summary>The slot's authored config, null until first enable.
        /// Read-only here. Creation happens in the enable setter only.</summary>
        private RumbleAudioConfig RumbleAudioCfg => SlotMenuSet?.RumbleAudio;

        /// <summary>The four fixed voice rows (low, high, trigger left,
        /// trigger right), built once in the constructor.</summary>
        public ObservableCollection<RumbleAudioVoiceItem> RumbleAudioVoices { get; } = new();

        /// <summary>Master enable. The first enable authors the config
        /// with the four default voices. Disable keeps every authored
        /// setting and only silences the renderer.</summary>
        public bool RumbleAudioEnabled
        {
            get => RumbleAudioCfg?.Enabled ?? false;
            set
            {
                var set = SlotMenuSet;
                if (set == null) return;
                var cfg = set.RumbleAudio;
                if (cfg == null)
                {
                    if (!value) return;
                    cfg = new RumbleAudioConfig();
                    for (int i = 0; i < RumbleAudioConfig.SourceOrder.Length; i++)
                        cfg.Voices.Add(new RumbleAudioVoice
                        {
                            Source = RumbleAudioConfig.SourceOrder[i],
                            Enabled = true,
                            GainPercent = 100,
                            FrequencyHz = RumbleAudioConfig.DefaultFrequencyHz[i],
                        });
                    set.RumbleAudio = cfg;
                }
                if (cfg.Enabled == value) return;
                cfg.Enabled = value;
                OnPropertyChanged(nameof(RumbleAudioEnabled));
                NotifyRumbleAudioConfigChanged();
            }
        }

        private bool _refreshingRumbleAudioEndpoints;

        /// <summary>ComboBox-facing endpoint id. Empty targets the system
        /// default render endpoint. Guarded against the transient null
        /// write-back during ItemsSource rebuilds (the mirror-source
        /// picker documents the same hazard).</summary>
        public string RumbleAudioEndpointId
        {
            get => RumbleAudioCfg?.EndpointId ?? string.Empty;
            set
            {
                if (_refreshingRumbleAudioEndpoints || value == null) return;
                var cfg = RumbleAudioCfg;
                if (cfg == null || cfg.EndpointId == value) return;
                cfg.EndpointId = value;
                OnPropertyChanged(nameof(RumbleAudioEndpointId));
                NotifyRumbleAudioConfigChanged();
            }
        }

        /// <summary>Speaker placement. Empty = mono (every voice on all
        /// channels), "Stereo" = controller stereo (low and left trigger
        /// left, high and right trigger right).</summary>
        public string RumbleAudioChannelMode
        {
            get => RumbleAudioCfg?.ChannelMode ?? string.Empty;
            set
            {
                if (value == null) return;
                var cfg = RumbleAudioCfg;
                if (cfg == null || cfg.ChannelMode == value) return;
                cfg.ChannelMode = value;
                OnPropertyChanged(nameof(RumbleAudioChannelMode));
                NotifyRumbleAudioConfigChanged();
            }
        }

        /// <summary>Master gain percent, 0..100, applied after per-voice
        /// gain. Default 50 keeps headroom for the four-voice sum. A file
        /// edited by hand can hold any number, and what is read here is the
        /// one the sound uses, as it is for the two settings below.</summary>
        public int RumbleAudioMasterGain
        {
            get => Math.Clamp(RumbleAudioCfg?.MasterGainPercent ?? 50, 0, 100);
            set
            {
                var cfg = RumbleAudioCfg;
                if (cfg == null) return;
                int v = Math.Clamp(value, 0, 100);
                if (cfg.MasterGainPercent == v) return;
                cfg.MasterGainPercent = v;
                OnPropertyChanged(nameof(RumbleAudioMasterGain));
                NotifyRumbleAudioConfigChanged();
            }
        }

        /// <summary>The strength every tone starts from at the weakest
        /// rumble, percent, 0..50 (#631). 0 is off.</summary>
        public int RumbleAudioMinimumOutput
        {
            get => Math.Clamp(RumbleAudioCfg?.MinimumOutputPercent ?? 0, 0, RumbleAudioConfig.MaxMinimumOutputPercent);
            set
            {
                var cfg = RumbleAudioCfg;
                if (cfg == null) return;
                int v = Math.Clamp(value, 0, RumbleAudioConfig.MaxMinimumOutputPercent);
                if (cfg.MinimumOutputPercent == v) return;
                cfg.MinimumOutputPercent = v;
                OnPropertyChanged(nameof(RumbleAudioMinimumOutput));
                NotifyRumbleAudioConfigChanged();
            }
        }

        /// <summary>The response curve's exponent, 0.20..1.00 (#631), stored
        /// in hundredths. 1 is a straight line.</summary>
        public double RumbleAudioResponseCurve
        {
            get => Math.Clamp(RumbleAudioCfg?.ResponseCurvePercent ?? RumbleAudioConfig.MaxResponseCurvePercent,
                RumbleAudioConfig.MinResponseCurvePercent, RumbleAudioConfig.MaxResponseCurvePercent) / 100.0;
            set
            {
                var cfg = RumbleAudioCfg;
                if (cfg == null || !double.IsFinite(value)) return;
                int v = (int)Math.Round(Math.Clamp(value * 100.0,
                    RumbleAudioConfig.MinResponseCurvePercent, RumbleAudioConfig.MaxResponseCurvePercent));
                if (cfg.ResponseCurvePercent == v) return;
                cfg.ResponseCurvePercent = v;
                OnPropertyChanged(nameof(RumbleAudioResponseCurve));
                NotifyRumbleAudioConfigChanged();
            }
        }

        /// <summary>Active render endpoints for the output picker. Reuses
        /// the mirror-source option shape (Id "" = system default).</summary>
        public System.Collections.ObjectModel.ObservableCollection<MirrorSourceOption> RumbleAudioEndpointOptions { get; } = new();

        /// <summary>Repopulates <see cref="RumbleAudioEndpointOptions"/>
        /// from the active render endpoints. Diff-syncs in place so the
        /// ComboBox selection rides through a refresh (never Clear()).
        /// A configured endpoint that is currently absent stays listed as
        /// unavailable so the fail-closed selection remains visible.</summary>
        public void RefreshRumbleAudioEndpoints()
        {
            _refreshingRumbleAudioEndpoints = true;
            try
            {
                string current = RumbleAudioEndpointId;
                var desired = new System.Collections.Generic.List<MirrorSourceOption>
                {
                    new MirrorSourceOption { Id = string.Empty, Name = Strings.Instance.Pad_Audio_SystemDefault },
                };
                try
                {
                    using var en = new NAudio.CoreAudioApi.MMDeviceEnumerator();
                    foreach (var dev in en.EnumerateAudioEndPoints(
                        NAudio.CoreAudioApi.DataFlow.Render, NAudio.CoreAudioApi.DeviceState.Active))
                    {
                        using (dev)
                            desired.Add(new MirrorSourceOption { Id = dev.ID, Name = dev.FriendlyName });
                    }
                }
                catch { }
                if (!string.IsNullOrEmpty(current)
                    && !desired.Any(o => o.Id == current))
                    desired.Add(new MirrorSourceOption { Id = current, Name = Strings.Instance.Pad_Audio_SourceUnavailable });

                for (int i = 0; i < desired.Count; i++)
                {
                    int j = -1;
                    for (int k = i; k < RumbleAudioEndpointOptions.Count; k++)
                        if (RumbleAudioEndpointOptions[k].Id == desired[i].Id) { j = k; break; }
                    if (j < 0) RumbleAudioEndpointOptions.Insert(i, desired[i]);
                    else
                    {
                        // Take the fresh caption with the retained instance.
                        // Keeping the instance is deliberate, keeping its old
                        // NAME was not: an endpoint that came back still read
                        // "unavailable", a renamed one kept its old name, and
                        // the system-default row kept the previous culture's
                        // word for it.
                        RumbleAudioEndpointOptions[j].Name = desired[i].Name;
                        if (j != i) RumbleAudioEndpointOptions.Move(j, i);
                    }
                }
                while (RumbleAudioEndpointOptions.Count > desired.Count)
                    RumbleAudioEndpointOptions.RemoveAt(RumbleAudioEndpointOptions.Count - 1);

                OnPropertyChanged(nameof(RumbleAudioEndpointId));
            }
            finally { _refreshingRumbleAudioEndpoints = false; }
        }

        /// <summary>Rebuilds the Bass Shakers group state from the slot's
        /// live MappingSet. Called beside <see cref="ReloadMenus"/> from
        /// every path that swaps or rewrites the slot set (profile apply,
        /// Workshop import, output-type change, Reset to Defaults, paste,
        /// Copy From Slot, slot delete).</summary>
        public void ReloadRumbleAudio()
        {
            var cfg = RumbleAudioCfg;
            for (int i = 0; i < RumbleAudioVoices.Count; i++)
                RumbleAudioVoices[i].LoadFrom(cfg?.FindVoice(RumbleAudioConfig.SourceOrder[i]));
            OnPropertyChanged(nameof(RumbleAudioEnabled));
            OnPropertyChanged(nameof(RumbleAudioEndpointId));
            OnPropertyChanged(nameof(RumbleAudioChannelMode));
            OnPropertyChanged(nameof(RumbleAudioMasterGain));
            OnPropertyChanged(nameof(RumbleAudioMinimumOutput));
            OnPropertyChanged(nameof(RumbleAudioResponseCurve));
            OnPropertyChanged(nameof(RumbleAudioTabVisible));
        }

        /// <summary>Writes one voice row's edits into the DTO voice,
        /// authoring the voice entry when the config predates it.</summary>
        internal void WriteRumbleAudioVoice(int index, bool enabled, int gainPercent, int frequencyHz)
        {
            var cfg = RumbleAudioCfg;
            if (cfg == null || (uint)index >= RumbleAudioConfig.SourceOrder.Length) return;
            string source = RumbleAudioConfig.SourceOrder[index];
            var voice = cfg.FindVoice(source);
            if (voice == null)
            {
                voice = new RumbleAudioVoice { Source = source };
                cfg.Voices.Add(voice);
            }
            voice.Enabled = enabled;
            voice.GainPercent = Math.Clamp(gainPercent, 0, 100);
            voice.FrequencyHz = Math.Clamp(frequencyHz,
                RumbleAudioConfig.MinFrequencyHz, RumbleAudioConfig.MaxFrequencyHz);
            NotifyRumbleAudioConfigChanged();
        }

        /// <summary>Every persisted edit funnels here. Marks the settings
        /// dirty (without it the change never reaches disk) and reconciles
        /// the renderer on a worker task. Reconcile touches WASAPI, so it
        /// must never run on the UI thread's critical path.</summary>
        // Debounced reconcile kick (audit: a gain-slider drag fired one
        // Task.Run + full COM endpoint enumeration per notch). One shared
        // 300 ms one-shot timer per VM: every change re-arms it, the
        // trailing edge runs a single reconcile with the final values.
        private System.Threading.Timer _rumbleAudioReconcileDebounce;

        private void NotifyRumbleAudioConfigChanged()
        {
            ConfigItemDirtyCallback?.Invoke();
            // Reconcile ONLY, never EnsureStarted: a debounce firing after
            // the engine stopped must not resurrect the reconcile worker.
            // ReconcileCore's commit gate rejects new players while the
            // worker timer is null, so a post-stop fire builds nothing
            // lasting, and the engine-start EnsureStarted re-arms the
            // worker for the running case.
            var timer = _rumbleAudioReconcileDebounce ??= new System.Threading.Timer(_ =>
            {
                try { RumbleAudioService.Reconcile(); }
                catch { }
            }, null, System.Threading.Timeout.Infinite, System.Threading.Timeout.Infinite);
            timer.Change(300, System.Threading.Timeout.Infinite);
        }

        private RelayCommand _resetRumbleAudioEnabledCommand;
        /// <summary>Per-row reset for the enable toggle. Default is off.</summary>
        public RelayCommand ResetRumbleAudioEnabledCommand =>
            _resetRumbleAudioEnabledCommand ??= new RelayCommand(() => RumbleAudioEnabled = false);

        private RelayCommand _resetRumbleAudioEndpointCommand;
        public RelayCommand ResetRumbleAudioEndpointCommand =>
            _resetRumbleAudioEndpointCommand ??= new RelayCommand(() => RumbleAudioEndpointId = string.Empty);

        private RelayCommand _resetRumbleAudioChannelModeCommand;
        public RelayCommand ResetRumbleAudioChannelModeCommand =>
            _resetRumbleAudioChannelModeCommand ??= new RelayCommand(() => RumbleAudioChannelMode = string.Empty);

        private RelayCommand _resetRumbleAudioMasterGainCommand;
        public RelayCommand ResetRumbleAudioMasterGainCommand =>
            _resetRumbleAudioMasterGainCommand ??= new RelayCommand(() => RumbleAudioMasterGain = 50);

        private RelayCommand _resetRumbleAudioMinimumOutputCommand;
        public RelayCommand ResetRumbleAudioMinimumOutputCommand =>
            _resetRumbleAudioMinimumOutputCommand ??= new RelayCommand(() => RumbleAudioMinimumOutput = 0);

        private RelayCommand _resetRumbleAudioResponseCurveCommand;
        public RelayCommand ResetRumbleAudioResponseCurveCommand =>
            _resetRumbleAudioResponseCurveCommand ??= new RelayCommand(() => RumbleAudioResponseCurve = 1.0);

        private RelayCommand _resetRumbleAudioAllCommand;
        /// <summary>Card-level Reset All: endpoint to system default, mono,
        /// master gain 50, no minimum output, a straight response curve,
        /// every voice to enabled / 100 / default carrier. Keeps Enabled as
        /// it is (the enable row's own reset covers it).</summary>
        public RelayCommand ResetRumbleAudioAllCommand =>
            _resetRumbleAudioAllCommand ??= new RelayCommand(() =>
            {
                if (RumbleAudioCfg == null) return;
                RumbleAudioEndpointId = string.Empty;
                RumbleAudioChannelMode = string.Empty;
                RumbleAudioMasterGain = 50;
                RumbleAudioMinimumOutput = 0;
                RumbleAudioResponseCurve = 1.0;
                foreach (var voice in RumbleAudioVoices)
                    voice.ResetToDefault();
            });

        private RelayCommand _rumbleAudioTestMinimumCommand;
        /// <summary>Plays the weakest rumble on the low voice for 1.5
        /// seconds, so the minimum output is found by feel. Every other test
        /// that reaches the shakers plays full rumble.</summary>
        public RelayCommand RumbleAudioTestMinimumCommand =>
            _rumbleAudioTestMinimumCommand ??= new RelayCommand(() =>
                RumbleAudioService.PulseTestVoice(PadIndex, 0, 1500, RumbleAudioService.WeakestRumble));

        private RelayCommand _rumbleAudioSweepCommand;
        /// <summary>Resonance finder: sweeps 20..120 Hz over eight seconds
        /// on the low-voice routing.</summary>
        public RelayCommand RumbleAudioSweepCommand =>
            _rumbleAudioSweepCommand ??= new RelayCommand(() =>
                RumbleAudioService.StartSweep(PadIndex, 8000));

        private RelayCommand _rumbleAudioStopTestCommand;
        public RelayCommand RumbleAudioStopTestCommand =>
            _rumbleAudioStopTestCommand ??= new RelayCommand(() =>
                RumbleAudioService.StopTest(PadIndex));

        // ═══════════════════════════════════════════════
        //  Simultaneous Press (SOCD), discussion #240
        //  Authoring UI over MappingSet.SocdMode / SocdPairs, the
        //  slot-scoped config Step 5 already applies to the FINAL combined
        //  output (SlotButtonSocd). Same MappingSet lane as Menus and
        //  RumbleAudio: reads and writes go through SlotMenuSet, every
        //  persisted edit marks dirty, and ReloadSocd re-seeds the rows on
        //  the same paths that reload those features.
        // ═══════════════════════════════════════════════

        /// <summary>Slot-type gate for the SOCD card. It shapes the slot's
        /// virtual controller BUTTON output, so KeyboardMouse (its own
        /// KbmConfig-bound twin card below) and MIDI (no button surface)
        /// hide it.</summary>
        public bool SocdCardVisible =>
            _outputType is VirtualControllerType.Xbox
            or VirtualControllerType.PlayStation
            or VirtualControllerType.Nintendo
            or VirtualControllerType.Extended;

        /// <summary>Gate for the KBM twin of the SOCD card: same card
        /// face, bound to KbmConfig (key pairs on the virtual keyboard
        /// output, #205). Mutually exclusive with SocdCardVisible.</summary>
        public bool KbmSocdCardVisible =>
            _outputType == VirtualControllerType.KeyboardMouse;

        /// <summary>Gate for the SOCD card proper. SOCD resolves opposing
        /// KEYBOARD directions, so a slot whose keyboard half is off has
        /// nothing for the card to configure and must not offer an editor for
        /// keys it cannot emit (#408).</summary>
        public bool KbmSocdEditorVisible =>
            _outputType == VirtualControllerType.KeyboardMouse
            && (_kbmConfig?.KeyboardEnabled ?? true);

        /// <summary>Gate for the mapping table's keyboard / mouse scope. The
        /// scope narrows what you look at inside what the mode already allows,
        /// so under a single-surface mode its only two outcomes are everything
        /// and nothing. Hiding it is what keeps Mouse Only plus a Keyboard
        /// scope from emptying the table with no explanation (#408).</summary>
        public bool KbmSurfaceScopeVisible =>
            _outputType == VirtualControllerType.KeyboardMouse
            && (_kbmConfig?.Surfaces ?? KbmSlotConfig.DefaultSurfaces) == KbmSlotConfig.DefaultSurfaces;

        /// <summary>True when the slot's pairs use the flat raw-index
        /// grammar ("12:13"). Mirrors the engine gate exactly: Step 5
        /// treats every Extended slot as raw-surface
        /// (SlotRawHidSurface == OutputType is Extended), so Extended
        /// pairs are indices and Xbox / PlayStation pairs are the
        /// WriteBoolTarget names.</summary>
        public bool SocdUsesRawIndices =>
            _outputType is VirtualControllerType.Extended
                or VirtualControllerType.Nintendo;

        // ── Keep Controller Awake (#270, discussion #263) ──
        //  Card over MappingSet.KeepAwake* (applied by Step 5 right before
        //  submit, the SOCD precedent). Games cut vibration and prompts on
        //  mouse/keyboard input; a held idle deflection keeps them treating
        //  the controller as active without touching the mapping pipeline.

        /// <summary>Gamepad-output slots only: the injection lives in the
        /// gpOut submit branch, so raw-surface (Extended / Nintendo), KBM,
        /// and MIDI slots hide the card.</summary>
        public bool KeepAwakeCardVisible =>
            _outputType is VirtualControllerType.Xbox
            or VirtualControllerType.PlayStation;

        public bool KeepAwakeEnabled
        {
            get => SlotMenuSet?.KeepAwakeEnabled ?? false;
            set
            {
                var set = SlotMenuSet;
                if (set == null || set.KeepAwakeEnabled == value) return;
                set.KeepAwakeEnabled = value;
                OnPropertyChanged(nameof(KeepAwakeEnabled));
                ConfigItemDirtyCallback?.Invoke();
            }
        }

        /// <summary>Sweeps the hold instead of parking it. For titles that
        /// gate vibration on the stick MOVING rather than on where it sits
        /// (@HaraDaya measured Prey (2017) doing exactly that, #263).</summary>
        public bool KeepAwakeMotion
        {
            get => SlotMenuSet?.KeepAwakeMotion ?? false;
            set
            {
                var set = SlotMenuSet;
                if (set == null || set.KeepAwakeMotion == value) return;
                set.KeepAwakeMotion = value;
                OnPropertyChanged(nameof(KeepAwakeMotion));
                ConfigItemDirtyCallback?.Invoke();
            }
        }

        /// <summary>Held axis, locale-stable: "" or "LX" (default), "LY",
        /// "RX", "RY".</summary>
        public string KeepAwakeAxis
        {
            get
            {
                string a = SlotMenuSet?.KeepAwakeAxis;
                return string.IsNullOrEmpty(a) ? "LX" : a;
            }
            set
            {
                if (value == null) return;
                var set = SlotMenuSet;
                if (set == null) return;
                string stored = value == "LX" ? "" : value;
                if (string.Equals(set.KeepAwakeAxis ?? "", stored, StringComparison.Ordinal)) return;
                set.KeepAwakeAxis = stored;
                OnPropertyChanged(nameof(KeepAwakeAxis));
                ConfigItemDirtyCallback?.Invoke();
            }
        }

        /// <summary>Axis picker options. Reuses the stick-axis strings the
        /// mapping grid already localizes.</summary>
        public System.Collections.Generic.IReadOnlyList<GyroLabeledOption> AvailableKeepAwakeAxes =>
            new[]
            {
                new GyroLabeledOption(() => Strings.Instance.Btn_LeftStickX,  "LX"),
                new GyroLabeledOption(() => Strings.Instance.Btn_LeftStickY,  "LY"),
                new GyroLabeledOption(() => Strings.Instance.Btn_RightStickX, "RX"),
                new GyroLabeledOption(() => Strings.Instance.Btn_RightStickY, "RY"),
            };

        /// <summary>Held deflection percent. The persisted 0 means unset
        /// and reads as the engine's default 25 (the reporter-proven
        /// value), so the card always shows the effective number.</summary>
        public int KeepAwakeDeflection
        {
            get
            {
                int v = SlotMenuSet?.KeepAwakeDeflection ?? 0;
                return v <= 0 ? 25 : Math.Clamp(v, 1, 90);
            }
            set
            {
                var set = SlotMenuSet;
                if (set == null) return;
                int clamped = Math.Clamp(value, 1, 90);
                if (set.KeepAwakeDeflection == clamped) return;
                set.KeepAwakeDeflection = clamped;
                OnPropertyChanged(nameof(KeepAwakeDeflection));
                ConfigItemDirtyCallback?.Invoke();
            }
        }

        private RelayCommand _resetKeepAwakeDeflectionCommand;
        public RelayCommand ResetKeepAwakeDeflectionCommand =>
            _resetKeepAwakeDeflectionCommand ??= new RelayCommand(() => KeepAwakeDeflection = 25);

        private RelayCommand _resetKeepAwakeAxisCommand;
        public RelayCommand ResetKeepAwakeAxisCommand =>
            _resetKeepAwakeAxisCommand ??= new RelayCommand(() => KeepAwakeAxis = "LX");

        private RelayCommand _resetKeepAwakeEnabledCommand;
        public RelayCommand ResetKeepAwakeEnabledCommand =>
            _resetKeepAwakeEnabledCommand ??= new RelayCommand(() => KeepAwakeEnabled = false);

        private RelayCommand _resetKeepAwakeMotionCommand;
        public RelayCommand ResetKeepAwakeMotionCommand =>
            _resetKeepAwakeMotionCommand ??= new RelayCommand(() => KeepAwakeMotion = false);

        private RelayCommand _resetKeepAwakeCardCommand;
        /// <summary>Card-level Reset All: disabled, axis and deflection
        /// back to the unset defaults.</summary>
        public RelayCommand ResetKeepAwakeCardCommand =>
            _resetKeepAwakeCardCommand ??= new RelayCommand(() =>
            {
                var set = SlotMenuSet;
                if (set == null) return;
                set.KeepAwakeEnabled = false;
                set.KeepAwakeAxis = "";
                set.KeepAwakeDeflection = 0;
                set.KeepAwakeMotion = false;
                ReloadKeepAwake();
                ConfigItemDirtyCallback?.Invoke();
            });

        /// <summary>Re-raises the card's bindings after the slot's set is
        /// swapped or reloaded (profile apply, reset, type switch).</summary>
        public void ReloadKeepAwake()
        {
            OnPropertyChanged(nameof(KeepAwakeCardVisible));
            OnPropertyChanged(nameof(KeepAwakeEnabled));
            OnPropertyChanged(nameof(KeepAwakeMotion));
            OnPropertyChanged(nameof(KeepAwakeAxis));
            OnPropertyChanged(nameof(AvailableKeepAwakeAxes));
            OnPropertyChanged(nameof(KeepAwakeDeflection));
        }

        /// <summary>SOCD mode, locale-stable: "" (off), "LastWins",
        /// "Neutral", "FirstWins". Stored on the slot's MappingSet so it
        /// rides profiles, Copy From Slot, and the export container.</summary>
        public string SocdMode
        {
            get => SlotMenuSet?.SocdMode ?? "";
            set
            {
                if (value == null) return;
                var set = SlotMenuSet;
                if (set == null || string.Equals(set.SocdMode, value, StringComparison.Ordinal)) return;
                set.SocdMode = value;
                OnPropertyChanged(nameof(SocdMode));
                OnPropertyChanged(nameof(SocdSummary));
                ConfigItemDirtyCallback?.Invoke();
            }
        }

        /// <summary>Mode dropdown options. Names are shared with the KBM
        /// Snap Tap bar (same state machine); descriptions are worded for
        /// buttons. Built fresh per read (tiny list) so a culture change
        /// re-letters through the ReloadSocd raise.</summary>
        public System.Collections.Generic.IReadOnlyList<SocdModeOption> AvailableSlotSocdModes
        {
            get
            {
                var s = Strings.Instance;
                return new[]
                {
                    new SocdModeOption { Value = "",          Name = s.Pad_Kbm_Socd_Mode_Off_Name,       Description = s.Pad_Socd_Mode_Off_Description },
                    new SocdModeOption { Value = "LastWins",  Name = s.Pad_Kbm_Socd_Mode_LastWins_Name,  Description = s.Pad_Socd_Mode_LastWins_Description },
                    new SocdModeOption { Value = "Neutral",   Name = s.Pad_Kbm_Socd_Mode_Neutral_Name,   Description = s.Pad_Socd_Mode_Neutral_Description },
                    new SocdModeOption { Value = "FirstWins", Name = s.Pad_Kbm_Socd_Mode_FirstWins_Name, Description = s.Pad_Socd_Mode_FirstWins_Description },
                };
            }
        }

        /// <summary>Pickable pair targets for Xbox / PlayStation slots: the
        /// 15 WriteBoolTarget names in the mapping grid's own lettering
        /// (PlayStation symbols on PlayStation slots). Values are the
        /// locale-stable target-name grammar SlotButtonSocd parses.</summary>
        public System.Collections.Generic.IReadOnlyList<GyroLabeledOption> SocdButtonOptions
        {
            get
            {
                var s = Strings.Instance;
                // The SAME test the row reseed uses to decide a row is a lettered
                // picker. Gating on the output type alone handed lettered
                // Extended slots the Xbox target names while their rows carried
                // wire indices, so the picker matched nothing and an edit wrote a
                // name into a field the raw runtime parses as an index.
                if (SocdUsesRawIndices && MacroButtonNames.IsLetteredProfile(ProfileId))
                {
                    // Lettered pickers over the raw-index grammar (the
                    // engine parses "6:7"): Value is the index STRING so
                    // Serialize's name branch emits the raw pair intact,
                    // Display is the same lettering the mapping grid uses.
                    var opts = new GyroLabeledOption[Models2D.NintendoPreviewMap.ButtonCount(ProfileId)];
                    for (int i = 0; i < opts.Length; i++)
                    {
                        int idx = i;
                        opts[i] = new GyroLabeledOption(
                            () => MacroButtonNames.RawButtonLabel(ProfileId, idx + 1),
                            idx.ToString(System.Globalization.CultureInfo.InvariantCulture));
                    }
                    return opts;
                }
                bool ps = _outputType == VirtualControllerType.PlayStation;
                // A DualShock 3 preset has Select and Start, as its rows say.
                bool ds3 = ps && HMaestroProfileCatalog.IsDualShock3(ProfileId);
                return new[]
                {
                    new GyroLabeledOption(() => ps ? "✕" : "A", "ButtonA"),
                    new GyroLabeledOption(() => ps ? "○" : "B", "ButtonB"),
                    new GyroLabeledOption(() => ps ? "◻" : "X", "ButtonX"),
                    new GyroLabeledOption(() => ps ? "△" : "Y", "ButtonY"),
                    new GyroLabeledOption(() => ps ? "L1" : s.Btn_LeftShoulder, "LeftShoulder"),
                    new GyroLabeledOption(() => ps ? "R1" : s.Btn_RightShoulder, "RightShoulder"),
                    new GyroLabeledOption(() => ps ? MacroButtonNames.PlayStationBack(ds3) : s.Btn_Back, "ButtonBack"),
                    new GyroLabeledOption(() => ps ? MacroButtonNames.PlayStationStart(ds3) : s.Btn_Start, "ButtonStart"),
                    new GyroLabeledOption(() => ps ? s.Btn_PS : s.Btn_Guide, "ButtonGuide"),
                    new GyroLabeledOption(() => ps ? "L3" : s.Btn_LeftStickButton, "LeftThumbButton"),
                    new GyroLabeledOption(() => ps ? "R3" : s.Btn_RightStickButton, "RightThumbButton"),
                    new GyroLabeledOption(() => s.Btn_DPadUp, "DPadUp"),
                    new GyroLabeledOption(() => s.Btn_DPadDown, "DPadDown"),
                    new GyroLabeledOption(() => s.Btn_DPadLeft, "DPadLeft"),
                    new GyroLabeledOption(() => s.Btn_DPadRight, "DPadRight"),
                };
            }
        }

        /// <summary>Editable projection of MappingSet.SocdPairs for the
        /// card's pair rows.</summary>
        public ObservableCollection<SlotSocdPairItem> SocdPairItems { get; } = new();

        private bool _syncingSocdPairs;

        /// <summary>Reserializes the rows into the pipe grammar. Called by
        /// row setters and the add / remove / reset commands.</summary>
        // Pair tokens the editor cannot display (the other slot type's
        // grammar after an output-type switch, or unresolvable names).
        // Preserved verbatim so an edit never erases them: the stored
        // field's contract is "malformed entries are dropped at parse,
        // never at save" (MappingSet.SocdPairs), and the engine already
        // ignores them harmlessly at runtime.
        private readonly System.Collections.Generic.List<string> _socdPreservedTokens = new();

        internal void OnSocdPairEdited()
        {
            if (_syncingSocdPairs) return;
            var set = SlotMenuSet;
            if (set == null) return;
            var sb = new System.Text.StringBuilder();
            foreach (var p in SocdPairItems)
            {
                string token = p.Serialize();
                if (token == null) continue;
                if (sb.Length > 0) sb.Append('|');
                sb.Append(token);
            }
            foreach (var kept in _socdPreservedTokens)
            {
                if (sb.Length > 0) sb.Append('|');
                sb.Append(kept);
            }
            string pairs = sb.ToString();
            if (string.Equals(set.SocdPairs, pairs, StringComparison.Ordinal)) return;
            set.SocdPairs = pairs;
            ConfigItemDirtyCallback?.Invoke();
        }

        /// <summary>Re-seeds the SOCD card from the slot's MappingSet.
        /// Called on the same paths that reload Menus and RumbleAudio
        /// (RebuildMappings, slot delete, Paste, Copy From Slot).</summary>
        public void ReloadSocd()
        {
            _syncingSocdPairs = true;
            try
            {
                SocdPairItems.Clear();
                _socdPreservedTokens.Clear();
                var set = SlotMenuSet;
                bool extended = SocdUsesRawIndices;
                if (set != null && !string.IsNullOrEmpty(set.SocdPairs))
                {
                    foreach (var token in set.SocdPairs.Split('|', StringSplitOptions.RemoveEmptyEntries))
                    {
                        int colon = token.IndexOf(':');
                        if (colon <= 0 || colon >= token.Length - 1) { _socdPreservedTokens.Add(token); continue; }
                        string a = token.Substring(0, colon).Trim();
                        string b = token.Substring(colon + 1).Trim();
                        if (extended)
                        {
                            if (!int.TryParse(a, out int ia) || !int.TryParse(b, out int ib)
                                || ia is < 0 or > 127 || ib is < 0 or > 127)
                            { _socdPreservedTokens.Add(token); continue; }
                            if (MacroButtonNames.IsLetteredProfile(ProfileId)
                                && ia < Models2D.NintendoPreviewMap.ButtonCount(ProfileId)
                                && ib < Models2D.NintendoPreviewMap.ButtonCount(ProfileId))
                            {
                                // Lettered picker row over the same raw
                                // grammar; indices past the lettered range
                                // keep the numeric editor below.
                                SocdPairItems.Add(new SlotSocdPairItem(this,
                                    ia.ToString(System.Globalization.CultureInfo.InvariantCulture),
                                    ib.ToString(System.Globalization.CultureInfo.InvariantCulture)));
                                continue;
                            }
                            SocdPairItems.Add(new SlotSocdPairItem(this, ia, ib));
                        }
                        else
                        {
                            // Display only names the engine resolves, the
                            // same leniency SlotButtonSocd.ParsePairs
                            // applies at runtime, but PRESERVE the token:
                            // it may be the other slot type's grammar and
                            // must survive a round trip through this
                            // editor (the stored field's own contract).
                            if (PadForge.Common.Input.SlotButtonSocd.ResolveGamepadMask(a) == 0
                                || PadForge.Common.Input.SlotButtonSocd.ResolveGamepadMask(b) == 0)
                            { _socdPreservedTokens.Add(token); continue; }
                            SocdPairItems.Add(new SlotSocdPairItem(this, a, b));
                        }
                    }
                }
            }
            finally
            {
                _syncingSocdPairs = false;
            }
            OnPropertyChanged(nameof(SocdMode));
            OnPropertyChanged(nameof(SocdCardVisible));
            OnPropertyChanged(nameof(KbmSocdCardVisible));
            OnPropertyChanged(nameof(KbmSocdEditorVisible));
            OnPropertyChanged(nameof(SocdUsesRawIndices));
            OnPropertyChanged(nameof(AvailableSlotSocdModes));
            OnPropertyChanged(nameof(SocdSummary));
            OnPropertyChanged(nameof(SocdButtonOptions));
        }

        private RelayCommand _addSocdPairCommand;
        /// <summary>Appends a fresh pair for the user to retarget: the
        /// D-Pad Left / Right opposites on gamepad slots, raw indices
        /// 0 and 1 on Extended slots.</summary>
        public RelayCommand AddSocdPairCommand =>
            _addSocdPairCommand ??= new RelayCommand(() =>
            {
                // Same classification again: a lettered raw profile gets a picker
                // row over the index grammar, everything else raw gets the
                // numeric editors. Keyed on the output type alone, a lettered
                // Extended slot added a numeric row into a card whose loaded rows
                // were pickers.
                SocdPairItems.Add(SocdUsesRawIndices && MacroButtonNames.IsLetteredProfile(ProfileId)
                    ? new SlotSocdPairItem(this, "0", "1")
                    : SocdUsesRawIndices
                    ? new SlotSocdPairItem(this, 0, 1)
                    : new SlotSocdPairItem(this, "DPadLeft", "DPadRight"));
                OnSocdPairEdited();
            });

        private RelayCommand<SlotSocdPairItem> _removeSocdPairCommand;
        public RelayCommand<SlotSocdPairItem> RemoveSocdPairCommand =>
            _removeSocdPairCommand ??= new RelayCommand<SlotSocdPairItem>(item =>
            {
                if (item == null) return;
                SocdPairItems.Remove(item);
                OnSocdPairEdited();
            });

        private RelayCommand _resetSocdModeCommand;
        /// <summary>Per-row reset for the mode combo. Default is off.</summary>
        public RelayCommand ResetSocdModeCommand =>
            _resetSocdModeCommand ??= new RelayCommand(() => SocdMode = "");

        private RelayCommand _resetSocdCardCommand;
        /// <summary>Card-level Reset All: mode off, every pair removed.</summary>
        public RelayCommand ResetSocdCardCommand =>
            _resetSocdCardCommand ??= new RelayCommand(() =>
            {
                SocdMode = "";
                SocdPairItems.Clear();
                // The preserved tokens go too. They are pairs authored under
                // the OTHER slot grammar, kept verbatim so an ordinary edit
                // never erases them, and the publish below appends them back
                // into the stored field. A card-level Reset All is not an
                // ordinary edit: it says every pair is removed, and leaving
                // them meant they returned as live pairs the moment the
                // slot's grammar matched again.
                _socdPreservedTokens.Clear();
                OnSocdPairEdited();
            });

        /// <summary>One editable SOCD pair row (#240). Gamepad rows carry
        /// two target NAMES for the pickers; Extended rows carry two raw
        /// button INDICES for the numeric boxes. Edits reserialize the
        /// owning slot's MappingSet.SocdPairs.</summary>
        public sealed class SlotSocdPairItem : ObservableObject
        {
            private readonly PadViewModel _owner;

            /// <summary>Gamepad-name row.</summary>
            internal SlotSocdPairItem(PadViewModel owner, string targetA, string targetB)
            {
                _owner = owner;
                IsExtended = false;
                _targetA = targetA;
                _targetB = targetB;
            }

            /// <summary>Extended raw-index row.</summary>
            internal SlotSocdPairItem(PadViewModel owner, int indexA, int indexB)
            {
                _owner = owner;
                IsExtended = true;
                _indexA = indexA;
                _indexB = indexB;
            }

            /// <summary>True when this row edits flat raw indices (the
            /// Extended grammar) instead of target names.</summary>
            public bool IsExtended { get; }

            private string _targetA;
            public string TargetA
            {
                get => _targetA;
                set
                {
                    // Ignore the transient null write-back a ComboBox emits
                    // while its ItemsSource rebuilds. Removal is the row's
                    // only sanctioned clear path.
                    if (value == null) return;
                    if (SetProperty(ref _targetA, value))
                        _owner?.OnSocdPairEdited();
                }
            }

            private string _targetB;
            public string TargetB
            {
                get => _targetB;
                set
                {
                    if (value == null) return;
                    if (SetProperty(ref _targetB, value))
                        _owner?.OnSocdPairEdited();
                }
            }

            private int _indexA;
            public int IndexA
            {
                get => _indexA;
                set
                {
                    if (SetProperty(ref _indexA, Math.Clamp(value, 0, 127)))
                        _owner?.OnSocdPairEdited();
                }
            }

            private int _indexB;
            public int IndexB
            {
                get => _indexB;
                set
                {
                    if (SetProperty(ref _indexB, Math.Clamp(value, 0, 127)))
                        _owner?.OnSocdPairEdited();
                }
            }

            /// <summary>Items source for both pickers on gamepad rows.</summary>
            public System.Collections.Generic.IReadOnlyList<GyroLabeledOption> ButtonOptions
                => _owner?.SocdButtonOptions;

            /// <summary>The row's "A:B" token, or null when the row is not
            /// yet a valid pair (same-target or unresolved halves are kept
            /// on screen for the user to finish, and dropped from the
            /// persisted grammar exactly as the engine parser would drop
            /// them).</summary>
            internal string Serialize()
            {
                if (IsExtended)
                {
                    if (_indexA == _indexB) return null;
                    return _indexA.ToString(System.Globalization.CultureInfo.InvariantCulture)
                        + ":" + _indexB.ToString(System.Globalization.CultureInfo.InvariantCulture);
                }
                if (string.IsNullOrEmpty(_targetA) || string.IsNullOrEmpty(_targetB)) return null;
                if (string.Equals(_targetA, _targetB, StringComparison.Ordinal)) return null;
                return _targetA + ":" + _targetB;
            }
        }

        /// <summary>One Bass Shakers voice row (#236). Keyed by voice
        /// index into <see cref="RumbleAudioConfig.SourceOrder"/>. Edits
        /// route through the owner so the row never holds a reference to
        /// a DTO the profile-apply path may have replaced.</summary>
        public sealed partial class RumbleAudioVoiceItem : ObservableObject
        {
            private readonly PadViewModel _owner;
            private readonly int _index;
            private bool _loading;
            private bool _enabled = true;
            private int _gainPercent = 100;
            private int _frequencyHz;
            private double _meterLevel;

            internal RumbleAudioVoiceItem(PadViewModel owner, int index)
            {
                _owner = owner;
                _index = index;
                _frequencyHz = RumbleAudioConfig.DefaultFrequencyHz[index];
            }

            /// <summary>Localized row label, live lookup so a language
            /// switch re-renders without rebuilding the list.</summary>
            public string Label => _index switch
            {
                0 => Strings.Instance.Pad_RumbleAudio_Voice_Low,
                1 => Strings.Instance.Pad_RumbleAudio_Voice_High,
                2 => Strings.Instance.Pad_RumbleAudio_Voice_TriggerLeft,
                _ => Strings.Instance.Pad_RumbleAudio_Voice_TriggerRight,
            };

            /// <summary>Per-row reset tooltip, "Reset {Row}" per canon.</summary>
            public string ResetTooltip => _index switch
            {
                0 => Strings.Instance.Pad_RumbleAudio_ResetVoiceLow,
                1 => Strings.Instance.Pad_RumbleAudio_ResetVoiceHigh,
                2 => Strings.Instance.Pad_RumbleAudio_ResetVoiceTriggerLeft,
                _ => Strings.Instance.Pad_RumbleAudio_ResetVoiceTriggerRight,
            };

            /// <summary>Has the row's label and its reset's tooltip read
            /// again: the language changed.</summary>
            internal void RaiseWords()
            {
                OnPropertyChanged(nameof(Label));
                OnPropertyChanged(nameof(ResetTooltip));
            }

            /// <summary>Per-voice enable. Gain and frequency stay authored
            /// while muted.</summary>
            public bool Enabled
            {
                get => _enabled;
                set { if (SetProperty(ref _enabled, value)) Push(); }
            }

            /// <summary>Voice gain percent, 0..100, before master gain.</summary>
            public int GainPercent
            {
                get => _gainPercent;
                set
                {
                    int v = Math.Clamp(value, 0, 100);
                    if (SetProperty(ref _gainPercent, v)) Push();
                }
            }

            /// <summary>Sine carrier frequency in Hz, 20..120.</summary>
            public int FrequencyHz
            {
                get => _frequencyHz;
                set
                {
                    int v = Math.Clamp(value,
                        RumbleAudioConfig.MinFrequencyHz, RumbleAudioConfig.MaxFrequencyHz);
                    if (SetProperty(ref _frequencyHz, v)) Push();
                }
            }

            /// <summary>Live activity 0..100 for the row meter, written by
            /// the page's meter timer. Never persisted.</summary>
            public double MeterLevel
            {
                get => _meterLevel;
                set => SetProperty(ref _meterLevel, value);
            }

            private RelayCommand _testCommand;
            /// <summary>Plays this voice for 1.5 seconds at authored gain.</summary>
            public RelayCommand TestCommand =>
                _testCommand ??= new RelayCommand(() =>
                    RumbleAudioService.PulseTestVoice(_owner.PadIndex, _index, 1500));

            private RelayCommand _resetCommand;
            /// <summary>Row reset: enabled, gain 100, default carrier.</summary>
            public RelayCommand ResetCommand =>
                _resetCommand ??= new RelayCommand(ResetToDefault);

            internal void ResetToDefault()
            {
                Enabled = true;
                GainPercent = 100;
                FrequencyHz = RumbleAudioConfig.DefaultFrequencyHz[_index];
            }

            /// <summary>Re-seeds the row from the DTO voice (null reads as
            /// the source's default voice) without writing back.</summary>
            internal void LoadFrom(RumbleAudioVoice voice)
            {
                _loading = true;
                try
                {
                    Enabled = voice?.Enabled ?? true;
                    GainPercent = voice?.GainPercent ?? 100;
                    FrequencyHz = voice?.FrequencyHz ?? RumbleAudioConfig.DefaultFrequencyHz[_index];
                }
                finally { _loading = false; }
                OnPropertyChanged(nameof(Label));
                OnPropertyChanged(nameof(ResetTooltip));
            }

            private void Push()
            {
                if (_loading) return;
                _owner.WriteRumbleAudioVoice(_index, _enabled, _gainPercent, _frequencyHz);
            }
        }

        // ═══════════════════════════════════════════════
        //  Active config tab
        // ═══════════════════════════════════════════════

        private int _selectedConfigTab;

        /// <summary>
        /// 0 Preview, 1 Macros, 2 Mappings, 3 Sticks, 4 Triggers, 5 Force
        /// Feedback, 6 Adaptive Triggers, 7 Lighting, 8 Gyro, 9 Impulse
        /// Triggers, 10 Touchpad, 11 Wheel, 12 Audio, 13 Pointer, 14 Mouse,
        /// 15 Menus, 16 Bass Shakers, 17 Output. The page shows the section
        /// that holds the tab (PadViewModel.Sections.cs).
        /// </summary>
        public int SelectedConfigTab
        {
            get => _selectedConfigTab;
            set
            {
                if (_selectedConfigTab == value) return;
                int oldSection = SelectedSection;
                int oldButtonsView = ButtonsViewIndex;
                int section = SectionOfTab(value);
                // Remembered before the change is raised, so a listener that
                // asks which part shows reads the new one.
                if (section >= 0) _lastTabOfSection[section] = value;
                // Buttons went from the picture to the list or back. The
                // table's rows follow before the change is raised, so the
                // page finds the rows of the view it is about to draw.
                bool buttonsViewChanged = ButtonsViewIndex != oldButtonsView;
                if (buttonsViewChanged) ApplyMappingPickerFilter();
                SetProperty(ref _selectedConfigTab, value);
                section = SelectedSection;
                if (section != oldSection) OnPropertyChanged(nameof(SelectedSection));
                if (buttonsViewChanged) RaiseButtonsViewChanged();
                else if (section == MacrosSection) RaiseMacrosPartChanged();
                // Audio and Bass Shakers are groups of a stacked section. A
                // jump to one by its number refreshes it here. When its
                // section comes on the page some other way, the page asks
                // for the refresh, since only the page knows whether the
                // selected device has the group.
                if (value == AudioTabIndex) RefreshAudioGroup();
                else if (value == BassShakersTabIndex) RefreshBassShakersGroup();
            }
        }

        /// <summary>The Audio group comes on the page: re-derive the
        /// sound-macro list, the selected device's speaker capability, and
        /// the mirror-source endpoint list.</summary>
        public void RefreshAudioGroup()
        {
            OnPropertyChanged(nameof(SoundMacros));
            OnPropertyChanged(nameof(HasNoSoundMacros));
            OnPropertyChanged(nameof(SelectedDeviceHasSpeaker));
            OnPropertyChanged(nameof(SelectedDeviceHasDspChain));
            OnPropertyChanged(nameof(SelectedDeviceHasHeadphoneJack));
            OnPropertyChanged(nameof(SelectedDeviceHasHeadsetAndSpeakerPath));
            OnPropertyChanged(nameof(SelectedDeviceIsDualSenseFamily));
            OnPropertyChanged(nameof(SelectedDeviceHasDs5AudioBuffer));
            OnPropertyChanged(nameof(SelectedDeviceHasNoSpeaker));
            OnPropertyChanged(nameof(SelectedDeviceHasOutputPath));
            OnPropertyChanged(nameof(SelectedDeviceHasHapticTones));
            OnPropertyChanged(nameof(SelectedDeviceHasSampledGrips));
            OnPropertyChanged(nameof(SelectedDevicePlaysHaptics));
            OnPropertyChanged(nameof(SelectedDeviceHasToneFilter));
            OnPropertyChanged(nameof(MirrorEngageSelectedInput));
            RefreshMirrorSources();
        }

        /// <summary>The Bass Shakers group comes on the page: re-enumerate
        /// render endpoints so hot-plugged devices show up, and re-seed the
        /// rows from the slot set.</summary>
        public void RefreshBassShakersGroup()
        {
            RefreshRumbleAudioEndpoints();
            ReloadRumbleAudio();
        }

        /// <summary>Tab number of the Audio group (issue #83).</summary>
        public const int AudioTabIndex = 12;

        private bool _annotationOverlayEnabled = true;

        /// <summary>Controller-preview annotation overlay, shared by the 2D and
        /// 3D hosts (#175 roadmap 1). On at first, as the Buttons board opens
        /// with the button labels shown (#574). Session-only by design: not
        /// written to PadSetting, not in the MarkDirty allowlist.</summary>
        public bool AnnotationOverlayEnabled
        {
            get => _annotationOverlayEnabled;
            set => SetProperty(ref _annotationOverlayEnabled, value);
        }

        // ═══════════════════════════════════════════════
        //  Commands
        // ═══════════════════════════════════════════════

        private RelayCommand _testRumbleCommand;
        public RelayCommand TestRumbleCommand =>
            _testRumbleCommand ??= new RelayCommand(
                () => TestRumbleRequested?.Invoke(this, EventArgs.Empty),
                () => IsDeviceOnline);

        public event EventHandler TestRumbleRequested;

        /// <summary>Raised to test only the left motor.</summary>
        public event EventHandler TestLeftMotorRequested;
        public void FireTestLeftMotor() => TestLeftMotorRequested?.Invoke(this, EventArgs.Empty);

        /// <summary>Raised to test only the right motor.</summary>
        public event EventHandler TestRightMotorRequested;
        public void FireTestRightMotor() => TestRightMotorRequested?.Invoke(this, EventArgs.Empty);

        /// <summary>Raised to test only the left impulse trigger motor.</summary>
        public event EventHandler TestLeftImpulseTriggerRequested;

        /// <summary>Raised to test only the right impulse trigger motor.</summary>
        public event EventHandler TestRightImpulseTriggerRequested;

        private RelayCommand _testLeftImpulseTriggerCommand;
        public RelayCommand TestLeftImpulseTriggerCommand =>
            _testLeftImpulseTriggerCommand ??= new RelayCommand(
                () => TestLeftImpulseTriggerRequested?.Invoke(this, EventArgs.Empty),
                () => IsDeviceOnline);

        private RelayCommand _testRightImpulseTriggerCommand;
        public RelayCommand TestRightImpulseTriggerCommand =>
            _testRightImpulseTriggerCommand ??= new RelayCommand(
                () => TestRightImpulseTriggerRequested?.Invoke(this, EventArgs.Empty),
                () => IsDeviceOnline);

        /// <summary>Whether the row is what a recording of
        /// <paramref name="target"/> waits for, under either of its names.</summary>
        private static bool IsRecordTargetOf(MappingItem row, string target)
            => !string.IsNullOrEmpty(target)
                && (string.Equals(row.TargetSettingName, target, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(row.NegSettingName, target, StringComparison.OrdinalIgnoreCase));

        /// <summary>
        /// The TargetSettingName of the mapping currently being recorded
        /// (single-click or Map All). Null when idle. Used to drive
        /// controller-tab element flashing.
        /// </summary>
        private string _currentRecordingTarget;
        public string CurrentRecordingTarget
        {
            get => _currentRecordingTarget;
            set
            {
                if (!SetProperty(ref _currentRecordingTarget, value)) return;
                // The row that records flashes in the list, whichever of its
                // sources the input will land on.
                foreach (var row in Mappings)
                    row.IsRecordTarget = IsRecordTargetOf(row, value);
                // The bar under the picture follows what is being recorded,
                // and the line there says so (#574). A recording that starts
                // ends any word on why the last one could not.
                if (!string.IsNullOrEmpty(value))
                {
                    PickedTarget = value;
                    ClearRecordRefusal();
                }
                RaiseListeningChanged();
            }
        }

        private RelayCommand _clearMappingsCommand;
        public RelayCommand ClearMappingsCommand =>
            _clearMappingsCommand ??= new RelayCommand(ClearAllMappings);

        private void ClearAllMappings() => ClearMappingRows(Mappings);

        /// <summary>Clears the rows given as Clear All clears every row: the
        /// one clear, which an assistant's set_mappings also takes, for every row with
        /// clear_all and for each row it gives an empty source (#600).</summary>
        internal void ClearMappingRows(System.Collections.Generic.IEnumerable<MappingItem> rows)
        {
            // Stop a recording that would land in a cleared row first. A Map
            // All walk or a single-row record writes its result into the row
            // instance when it completes, so one landing after this walk
            // repopulated a row the user had just cleared, with nothing on
            // screen to say why. Clear All stops it whatever it records. A
            // program's clear of other rows (set_mappings with an empty
            // source for each row it names) leaves the user's walk or
            // recording of another row running.
            var cleared = rows.ToList();
            bool every = cleared.Count >= Mappings.Count && Mappings.All(cleared.Contains);
            if (every || cleared.Any(m => IsRecordTargetOf(m, CurrentRecordingTarget)))
            {
                if (IsMapAllActive || !string.IsNullOrEmpty(CurrentRecordingTarget))
                {
                    IsMapAllActive = false;
                    MapAllCancelRequested?.Invoke(this, EventArgs.Empty);
                }
                CurrentRecordingTarget = null;
            }
            // A clear of every row on the Base layer is the user's word on each
            // of them, the empty ones included, so nothing a device of the slot
            // is still owed is filled after it. A shift layer's rows carry no
            // default.
            if (every && ActiveLayerMask == "Base" && DeviceService.CancelOwedMappingForSlot(PadIndex))
                ConfigItemDirtyCallback?.Invoke();

            foreach (var m in cleared)
            {
                m.StopRecording(anySource: true);
                m.SourceDescriptor = string.Empty;
                m.NegSourceDescriptor = string.Empty;
                m.IsInverted = false;
                m.IsHalfAxis = false;
                // The ENTIRE row surface, by owner ruling (2026-07-30):
                // "EVERYTHING in the mapping tab table should be cleared
                // with a clear all." Round 40 had already widened the clear
                // to the flag family after a stale Bidirectional or
                // InvertOutput rode the next primary; the sensitivities were
                // briefly carved out as tuning, and the ruling closed that
                // carve-out: a cleared row hands NOTHING to the next
                // mapping, multipliers included.
                m.IsBidirectional = false;
                m.InvertOutput = false;
                m.ParamAccel = 0;
                m.LoadShapingAndGates(null);
                m.LoadMouseTravel(null);
                m.GyroSensitivity = 1.0;
                m.MouseCursorSensitivity = 1.0;
                m.IrPointerSensitivity = 1.0;
                m.Sensitivity = 1.0;
                m.NoInherit = false;
                // The stateful primary kind (Incremental / Ramped /
                // InvertOnHold) resets to a plain Direct holder, the same
                // reset hydration uses for an unmapped row.
                m.LoadPrimaryKind(null);
                m.MappingDeadZone = 50;
                // Drop the device-origin tag too — leaving the GUID
                // behind would surface a stale subtitle and make the
                // next picker selection inherit the wrong device.
                m.PrimarySourceDeviceGuid = string.Empty;
                m.PrimarySourceDeviceLabel = string.Empty;
                // Multi-source rows: clear extra sources AND the
                // combine + custom-formula state so the cleared row
                // truly looks brand-new (was leaving extras + the
                // user's formula behind, which then re-promoted via
                // the merge as soon as the user added a primary).
                m.ExtraSources.Clear();
                m.CombineMode = string.Empty;
                m.CombineExpression = string.Empty;
                m.TrimDeadzone = 25;
                m.TrimRate = 100;
                m.TrimResetOnRelease = true;
                m.MotionResponse = "";
                m.MotionSpeed = Engine.Data.MappingRow.DefaultMotionSpeed;
                m.MotionMinSpeed = 0;
                m.MotionAngle = Engine.Data.MappingRow.DefaultMotionAngle;
                m.MotionDeadzone = Engine.Data.MappingRow.DefaultMotionDeadzone;
                m.SyncSelectedInputFromDescriptor();
            }
        }

        // ── Copy / Paste / Copy From ──

        /// <summary>
        /// Raised when the user wants to copy the current device's settings to the clipboard.
        /// MainWindow/InputService handles reading the PadSetting and calling ToJson().
        /// </summary>
        public event EventHandler CopySettingsRequested;

        private RelayCommand _copySettingsCommand;
        public RelayCommand CopySettingsCommand =>
            _copySettingsCommand ??= new RelayCommand(
                () => CopySettingsRequested?.Invoke(this, EventArgs.Empty),
                () => HasSelectedDevice || (PadIndex >= 0
                    && PadIndex < SettingsManager.SlotCreated.Length && SettingsManager.SlotCreated[PadIndex]));

        /// <summary>
        /// Raised when the user wants to paste settings from the clipboard.
        /// MainWindow/InputService handles parsing and applying.
        /// </summary>
        public event EventHandler PasteSettingsRequested;

        private RelayCommand _pasteSettingsCommand;
        public RelayCommand PasteSettingsCommand =>
            _pasteSettingsCommand ??= new RelayCommand(
                () => PasteSettingsRequested?.Invoke(this, EventArgs.Empty),
                () => HasSelectedDevice || (PadIndex >= 0
                    && PadIndex < SettingsManager.SlotCreated.Length && SettingsManager.SlotCreated[PadIndex]));

        /// <summary>A program's Paste of a controller's settings (#600): the
        /// paste lands the text its question card read
        /// (<see cref="PasteTextEventArgs"/>), and the clipboard is not read
        /// again.</summary>
        internal void PasteSettingsText(string text) => PasteSettingsRequested?.Invoke(this, new PasteTextEventArgs(text));

        /// <summary>
        /// Raised when the user wants to copy settings from another device.
        /// MainWindow handles showing the picker dialog.
        /// </summary>
        public event EventHandler CopyFromRequested;

        private RelayCommand _copyFromCommand;
        public RelayCommand CopyFromCommand =>
            _copyFromCommand ??= new RelayCommand(
                () => CopyFromRequested?.Invoke(this, EventArgs.Empty),
                () => HasSelectedDevice || (PadIndex >= 0
                    && PadIndex < SettingsManager.SlotCreated.Length && SettingsManager.SlotCreated[PadIndex]));

        // ── Map All ──

        /// <summary>Raised to request recording for the current Map All item.</summary>
        public event EventHandler<MappingItem> MapAllRecordRequested;

        /// <summary>Raised to cancel a row's recording in progress, Map All's
        /// or a single one.</summary>
        public event EventHandler MapAllCancelRequested;

        private bool _isMapAllActive;
        public bool IsMapAllActive
        {
            get => _isMapAllActive;
            set
            {
                if (SetProperty(ref _isMapAllActive, value))
                {
                    OnPropertyChanged(nameof(MapAllButtonText));
                    OnPropertyChanged(nameof(MapAllButtonTooltip));
                    _mapAllCommand?.NotifyCanExecuteChanged();
                }
            }
        }

        public string MapAllButtonText =>
            IsMapAllActive ? Strings.Instance.Common_Stop : Strings.Instance.Pad_MapAll;

        public string MapAllButtonTooltip =>
            IsMapAllActive ? Strings.Instance.Common_Stop : Strings.Instance.Pad_MapAllOneByOne;

        /// <summary>When true, the current Map All step is recording the negative direction of an axis.</summary>
        internal bool MapAllRecordingNeg { get; set; }

        private int _mapAllCurrentIndex;
        public int MapAllCurrentIndex
        {
            get => _mapAllCurrentIndex;
            set => SetProperty(ref _mapAllCurrentIndex, value);
        }

        private string _mapAllCurrentTarget;
        public string MapAllCurrentTarget
        {
            get => _mapAllCurrentTarget;
            set => SetProperty(ref _mapAllCurrentTarget, value);
        }

        private string _mapAllPromptText;
        /// <summary>Descriptive text shown on the line under the picture during Map All (e.g., "Press: A").</summary>
        public string MapAllPromptText
        {
            get => _mapAllPromptText;
            set
            {
                if (SetProperty(ref _mapAllPromptText, value)) RaiseListeningChanged();
            }
        }

        /// <summary>Timer used to add a short delay between Map All entries.</summary>
        private DispatcherTimer _mapAllDelayTimer;

        private RelayCommand _mapAllCommand;
        public RelayCommand MapAllCommand =>
            _mapAllCommand ??= new RelayCommand(StartMapAll, () => HasSelectedDevice && !IsMapAllActive && SelectedMappedDevice?.IsOnline == true);

        private void StartMapAll()
        {
            if (Mappings.Count == 0) return;

            // Ground-truth online recheck at click time. The command
            // predicate reads MappedDeviceInfo.IsOnline, which refreshes on
            // the dashboard lane (1 Hz-gated while the app is backgrounded),
            // and a poll-read failure marks UserDevice.IsOnline false
            // without raising DevicesUpdated. A click that reactivates the
            // window can therefore pass a stale CanExecute; starting anyway
            // walks every mapping into the recorder's no-device timeout.
            var selGuid = SelectedMappedDevice?.InstanceGuid ?? Guid.Empty;
            if (selGuid != Guid.Empty)
            {
                bool live = false;
                var devs = PadForge.Common.Input.SettingsManager.UserDevices;
                if (devs?.Items != null)
                {
                    lock (devs.SyncRoot)
                    {
                        foreach (var d in devs.Items)
                            if (d != null && d.InstanceGuid == selGuid && d.IsOnline)
                            { live = true; break; }
                    }
                }
                if (!live) return;
            }

            Views.PadPage.Recorder?.EndRunning();
            IsMapAllActive = true;
            MapAllCurrentIndex = 0;
            _mapAllCommand?.NotifyCanExecuteChanged();
            AdvanceMapAll();
        }

        /// <summary>Map All has asked the user for every row of the grid. On
        /// the Base layer a later preset goes by the rows as they are then, and
        /// by nothing cleared before
        /// (<see cref="PadForge.Engine.Data.UserSetting.UnmappedInputs"/>).</summary>
        private void ForgetUnmappedInputs()
        {
            if (ActiveLayerMask == "Base" && DeviceService.ForgetUnmappedInputs(PadIndex)) ConfigItemDirtyCallback?.Invoke();
        }

        private void AdvanceMapAll()
        {
            if (!IsMapAllActive) return;

            if (MapAllCurrentIndex >= Mappings.Count)
            {
                ForgetUnmappedInputs();
                StopMapAll();
                return;
            }

            var mapping = Mappings[MapAllCurrentIndex];

            // Skip non-recordable categories (touchpad inputs can't be
            // isolated by touch) and rows opted out of the bulk Map All
            // walk (e.g., the optional Xbox Series Share button — visible
            // and individually mappable but not in the default sequence).
            // A row the slot's surface mode hides is a row the engine will not
            // dispatch, so walking the user through it records a binding that
            // can never fire. Skipping is the whole point of the mode: a Mouse
            // Only slot must not prompt through a hundred keyboard keys (#408).
            if (!mapping.IsRecordable || !mapping.IncludeInMapAll
                || !RowMatchesSurface(mapping, "All", KbmConfig))
            {
                MapAllCurrentIndex++;
                AdvanceMapAll();
                return;
            }

            // Switch to the Mappings picture (tab 0) for stick axes so the 3D arrow is visible.
            // The 3D model shows only in the Mappings picture. If Map All was started from the
            // mapping list, the user wouldn't see the directional arrows otherwise.
            if (mapping.HasNegDirection)
                SelectedConfigTab = 0;

            // A Y axis asks for up first, which is its neg descriptor.
            bool oppositeFirst = mapping.RecordsOppositeFirst;

            if (MapAllRecordingNeg)
            {
                // Second phase: opposite direction from the first.
                // X: second=left (neg). Y: second=down (pos, because NegateAxis inverts).
                // Keep MapAllRecordingNeg=true until MapAllRecordRequested fires, so the
                // handler can distinguish Y second phase from Y first phase.
                string dirHint = $"({mapping.WayOf(!oppositeFirst).Arrow})";
                // Y: second phase targets pos descriptor (down in game).
                // X: second phase targets neg descriptor (left).
                string target = oppositeFirst ? mapping.TargetSettingName : mapping.NegSettingName;
                MapAllCurrentTarget = target;
                CurrentRecordingTarget = target;
                MapAllPromptText = string.Format(Strings.Instance.Pad_MapPrompt_Format, $"{mapping.TargetLabel} {dirHint}") + $"  ({MapAllCurrentIndex + 1}/{Mappings.Count})";
            }
            else
            {
                string suffix = "";
                if (mapping.HasNegDirection)
                {
                    // First phase: natural primary direction.
                    // X: first=right (pos). Y: first=up (neg, because NegateAxis inverts).
                    suffix = $" ({mapping.WayOf(oppositeFirst).Arrow})";
                }
                // Y: first phase targets neg descriptor (up in game).
                // X: first phase targets pos descriptor (right).
                string target = oppositeFirst ? mapping.NegSettingName : mapping.TargetSettingName;
                MapAllCurrentTarget = target;
                CurrentRecordingTarget = target;
                MapAllPromptText = string.Format(Strings.Instance.Pad_MapPrompt_Format, $"{mapping.TargetLabel}{suffix}") + $"  ({MapAllCurrentIndex + 1}/{Mappings.Count})";
            }
            MapAllRecordRequested?.Invoke(this, mapping);

            // Clear after firing so OnMapAllItemCompleted will advance the index
            // when the second-phase recording finishes.
            if (MapAllRecordingNeg)
                MapAllRecordingNeg = false;
        }

        /// <summary>Called when a Map All recording completes (success or timeout). Advances to next after a short delay.</summary>
        public void OnMapAllItemCompleted()
        {
            if (!IsMapAllActive) return;

            // Short delay so analog input (axis return to center) doesn't
            // accidentally trigger the next recording.
            _mapAllDelayTimer?.Stop();
            _mapAllDelayTimer = new DispatcherTimer
            {
                Interval = TimeSpan.FromMilliseconds(500)
            };
            _mapAllDelayTimer.Tick += (s, e) =>
            {
                _mapAllDelayTimer.Stop();
                _mapAllDelayTimer = null;
                if (!IsMapAllActive) return;

                // MapAllRecordingNeg=true means the first phase just finished and
                // a second phase is needed at the same index.  Stay on the same
                // mapping and let AdvanceMapAll show the opposite-direction prompt.
                if (!MapAllRecordingNeg)
                {
                    MapAllCurrentIndex++;
                }
                AdvanceMapAll();
            };
            _mapAllDelayTimer.Start();
        }

        public void StopMapAll()
        {
            _mapAllDelayTimer?.Stop();
            _mapAllDelayTimer = null;
            IsMapAllActive = false;
            MapAllRecordingNeg = false;
            MapAllCurrentTarget = null;
            CurrentRecordingTarget = null;
            MapAllPromptText = null;
            MapAllCancelRequested?.Invoke(this, EventArgs.Empty);
            _mapAllCommand?.NotifyCanExecuteChanged();
        }

        // ═══════════════════════════════════════════════
        //  State update (30Hz from InputService)
        // ═══════════════════════════════════════════════

        /// <summary>True for a slot whose preview is a picture of the
        /// PHYSICAL pad, lit by wire index off the raw surface, rather than
        /// of the virtual controller's output.
        ///
        /// <para>Both the raw bridge and the gamepad path write the same
        /// gamepad-shaped properties, so exactly one of them may own a given
        /// slot. This is the single answer to which, because when the two
        /// disagreed the later writer won and the earlier one's work
        /// vanished: the Valve families live under Extended, the gamepad
        /// path skipped only Nintendo, and every Valve press lit for one
        /// tick and went out. The 2015 pad showed it plainly, since its
        /// d-pad is the left trackpad and nothing on that pad ever
        /// lit.</para></summary>
        private bool PreviewRidesRawSurface =>
            _outputType == VirtualControllerType.Nintendo
            || (_outputType == VirtualControllerType.Extended
                && MacroButtonNames.IsValveLetteredProfile(ProfileId));

        public void UpdateFromEngineState(Gamepad gp, Engine.Vibration selectedDeviceVibration = null)
        {
            // A slot whose preview rides the raw surface has its
            // gamepad-shaped properties owned by UpdateNintendoPreviewFromRaw.
            // Writing them here stomped the bridge's values on every tick the
            // raw change-detect skipped, bouncing a held button's preview at
            // analog-jitter cadence (#215 preview flicker). The vibration
            // section below stays: the motor bars are fed by the feedback
            // lane, not the raw bridge.
            if (!PreviewRidesRawSurface)
            {
            ButtonA = gp.IsButtonPressed(Gamepad.A);
            ButtonB = gp.IsButtonPressed(Gamepad.B);
            ButtonX = gp.IsButtonPressed(Gamepad.X);
            ButtonY = gp.IsButtonPressed(Gamepad.Y);
            LeftShoulder = gp.IsButtonPressed(Gamepad.LEFT_SHOULDER);
            RightShoulder = gp.IsButtonPressed(Gamepad.RIGHT_SHOULDER);
            ButtonBack = gp.IsButtonPressed(Gamepad.BACK);
            ButtonStart = gp.IsButtonPressed(Gamepad.START);
            LeftThumbButton = gp.IsButtonPressed(Gamepad.LEFT_THUMB);
            RightThumbButton = gp.IsButtonPressed(Gamepad.RIGHT_THUMB);
            ButtonGuide = gp.IsButtonPressed(Gamepad.GUIDE);
            ButtonShare = gp.Share;
            ButtonMute = gp.MicMute;
            LeftPaddle = gp.LeftPaddle;
            RightPaddle = gp.RightPaddle;
            LeftFunction = gp.LeftFunction;
            RightFunction = gp.RightFunction;
            DPadUp = gp.IsButtonPressed(Gamepad.DPAD_UP);
            DPadDown = gp.IsButtonPressed(Gamepad.DPAD_DOWN);
            DPadLeft = gp.IsButtonPressed(Gamepad.DPAD_LEFT);
            DPadRight = gp.IsButtonPressed(Gamepad.DPAD_RIGHT);

            RawLeftTrigger = gp.LeftTrigger;
            RawRightTrigger = gp.RightTrigger;
            LeftTrigger = gp.LeftTrigger / 65535.0;
            RightTrigger = gp.RightTrigger / 65535.0;

            RawThumbLX = gp.ThumbLX;
            RawThumbLY = gp.ThumbLY;
            RawThumbRX = gp.ThumbRX;
            RawThumbRY = gp.ThumbRY;
            ThumbLX = (gp.ThumbLX - (double)short.MinValue) / 65535.0;
            ThumbLY = 1.0 - ((gp.ThumbLY - (double)short.MinValue) / 65535.0);
            ThumbRX = (gp.ThumbRX - (double)short.MinValue) / 65535.0;
            ThumbRY = 1.0 - ((gp.ThumbRY - (double)short.MinValue) / 65535.0);
            }

            if (selectedDeviceVibration != null)
            {
                // SelectedDeviceVibrationStates: the own scaled output of the
                // device picked in the header's Driven by list. Feeds the
                // Motor Activity bars of the Force Feedback and Impulse
                // Triggers groups (device-specific by design).
                DeviceLeftMotorDisplay = selectedDeviceVibration.LeftMotorSpeed / 65535.0;
                DeviceRightMotorDisplay = selectedDeviceVibration.RightMotorSpeed / 65535.0;
                DeviceLeftTriggerMotorDisplay = selectedDeviceVibration.LeftTriggerMotorSpeed / 65535.0;
                DeviceRightTriggerMotorDisplay = selectedDeviceVibration.RightTriggerMotorSpeed / 65535.0;
            }
        }

        /// <summary>
        /// Mirrors the per-slot combined touchpad state to the VM so the
        /// 2D / 3D / web previews can render finger dots and the click
        /// highlight. Only meaningful for PlayStation slots; harmless on
        /// other slot types (state stays at zero / false).
        /// </summary>
        public void UpdateFromTouchpadState(in Engine.TouchpadState tp)
        {
            TouchpadFinger0X = tp.X0;
            TouchpadFinger0Y = tp.Y0;
            TouchpadFinger0Down = tp.Down0;
            TouchpadFinger1X = tp.X1;
            TouchpadFinger1Y = tp.Y1;
            TouchpadFinger1Down = tp.Down1;
            TouchpadClickPressed = tp.Click;
        }

        /// <summary>
        /// Updates per-device stick/trigger values for the stick and trigger tab previews.
        /// Shows only the selected device's input, not the combined slot.
        /// Also syncs live values to StickConfigs/TriggerConfigs items.
        /// </summary>
        public void UpdateDeviceState(Gamepad gp)
        {
            // Speed belongs to the cards of a Keyboard + Mouse controller.
            bool hasSpeed = OutputType == VirtualControllerType.KeyboardMouse;
            DeviceRawLeftTrigger = gp.LeftTrigger;
            DeviceRawRightTrigger = gp.RightTrigger;
            DeviceLeftTrigger = gp.LeftTrigger / 65535.0;
            DeviceRightTrigger = gp.RightTrigger / 65535.0;

            DeviceRawThumbLX = gp.ThumbLX;
            DeviceRawThumbLY = gp.ThumbLY;
            DeviceRawThumbRX = gp.ThumbRX;
            DeviceRawThumbRY = gp.ThumbRY;
            DeviceThumbLX = PlaceOnAxis(gp.ThumbLX);
            DeviceThumbLY = 1.0 - PlaceOnAxis(gp.ThumbLY);
            DeviceThumbRX = PlaceOnAxis(gp.ThumbRX);
            DeviceThumbRY = 1.0 - PlaceOnAxis(gp.ThumbRY);

            // Sync live values to dynamic config items (full processing pipeline for preview)
            if (StickConfigs.Count > 0)
            {
                var (lvx, lox, lvy, loy) = ProcessStickForPreview(
                    DeviceThumbLX + LeftCenterOffsetX / 200.0,
                    DeviceThumbLY - LeftCenterOffsetY / 200.0,
                    LeftDeadZoneX, LeftDeadZoneY,
                    LeftAntiDeadZoneX, LeftAntiDeadZoneY,
                    LeftLinear, LeftMaxRangeX, LeftMaxRangeY,
                    LeftMaxRangeXNeg, LeftMaxRangeYNeg,
                    LeftSensitivityCurveX, LeftSensitivityCurveY,
                    (DeadZoneShape)LeftDeadZoneShape,
                    StickConfigs[0].SupportsBoundaryCalibration
                        ? BoundaryFromOffsetCenter(LeftThumbBoundaryMap, LeftCenterOffsetX, LeftCenterOffsetY) : null,
                    speed: hasSpeed ? LeftStickSensitivity : 1.0);
                StickConfigs[0].LiveX = lvx;
                StickConfigs[0].LiveY = lvy;
                StickConfigs[0].RawX = (short)Math.Clamp((lox - 0.5) * 2.0 * 32767, short.MinValue, short.MaxValue);
                StickConfigs[0].RawY = (short)Math.Clamp((0.5 - loy) * 2.0 * 32767, short.MinValue, short.MaxValue);
                // The cold input dot shows the RAW hardware position, pre-pipeline.
                // The center offset belongs only to the ProcessStickForPreview input
                // above (offset-before-deadzone, matching Step 3); baking it into
                // the raw dot too erased the calibration gap the two dots exist to
                // show, and dragged the input dot around with the offset sliders.
                StickConfigs[0].RawPosX = DeviceThumbLX;
                StickConfigs[0].RawPosY = DeviceThumbLY;
                StickConfigs[0].HardwareRawX = gp.ThumbLX;
                StickConfigs[0].HardwareRawY = gp.ThumbLY;
                UpdateStickCurveDots(StickConfigs[0], DeviceThumbLX, DeviceThumbLY);
            }
            if (StickConfigs.Count > 1)
            {
                (double visualX, double outputX, double visualY, double outputY) Tuned(double x, double y) => ProcessStickForPreview(
                    x, y,
                    RightDeadZoneX, RightDeadZoneY,
                    RightAntiDeadZoneX, RightAntiDeadZoneY,
                    RightLinear, RightMaxRangeX, RightMaxRangeY,
                    RightMaxRangeXNeg, RightMaxRangeYNeg,
                    RightSensitivityCurveX, RightSensitivityCurveY,
                    (DeadZoneShape)RightDeadZoneShape,
                    StickConfigs[1].SupportsBoundaryCalibration
                        ? BoundaryFromOffsetCenter(RightThumbBoundaryMap, RightCenterOffsetX, RightCenterOffsetY) : null,
                    speed: hasSpeed ? RightStickSensitivity : 1.0);
                double rvx, rox, rvy, roy;
                if (hasSpeed)
                {
                    // The scroll wheel. Step 3 tunes its two ways apart, and a
                    // way at rest takes no center offset (ApplyScrollOffset).
                    (rvx, rox, _, _) = Tuned(gp.ThumbRX == 0 ? 0.5 : DeviceThumbRX + RightCenterOffsetX / 200.0, 0.5);
                    (_, _, rvy, roy) = Tuned(0.5, gp.ThumbRY == 0 ? 0.5 : DeviceThumbRY - RightCenterOffsetY / 200.0);
                }
                else
                {
                    (rvx, rox, rvy, roy) = Tuned(DeviceThumbRX + RightCenterOffsetX / 200.0, DeviceThumbRY - RightCenterOffsetY / 200.0);
                }
                StickConfigs[1].LiveX = rvx;
                StickConfigs[1].LiveY = rvy;
                StickConfigs[1].RawX = (short)Math.Clamp((rox - 0.5) * 2.0 * 32767, short.MinValue, short.MaxValue);
                StickConfigs[1].RawY = (short)Math.Clamp((0.5 - roy) * 2.0 * 32767, short.MinValue, short.MaxValue);
                // Raw dot: no offset, same as the left stick above.
                StickConfigs[1].RawPosX = DeviceThumbRX;
                StickConfigs[1].RawPosY = DeviceThumbRY;
                StickConfigs[1].HardwareRawX = gp.ThumbRX;
                StickConfigs[1].HardwareRawY = gp.ThumbRY;
                UpdateStickCurveDots(StickConfigs[1], DeviceThumbRX, DeviceThumbRY);
            }
            if (TriggerConfigs.Count > 0)
            {
                var processed = ProcessTriggerForPreview(DeviceLeftTrigger, TriggerConfigs[0]);
                TriggerConfigs[0].LiveValue = processed;
                TriggerConfigs[0].RawNorm = DeviceLeftTrigger;
                TriggerConfigs[0].RawValue = (ushort)Math.Clamp((int)(DeviceLeftTrigger * 65535), 0, 65535);
                UpdateTriggerCurveDot(TriggerConfigs[0], DeviceLeftTrigger);
            }
            if (TriggerConfigs.Count > 1)
            {
                var processed = ProcessTriggerForPreview(DeviceRightTrigger, TriggerConfigs[1]);
                TriggerConfigs[1].LiveValue = processed;
                TriggerConfigs[1].RawNorm = DeviceRightTrigger;
                TriggerConfigs[1].RawValue = (ushort)Math.Clamp((int)(DeviceRightTrigger * 65535), 0, 65535);
                UpdateTriggerCurveDot(TriggerConfigs[1], DeviceRightTrigger);
            }
        }

        /// <summary>A signed axis value as a place from 0 to 1. The middle of
        /// the two ends lies between two values, and a stick at rest reads 0,
        /// so 0 is the middle. A place beside it is a push to the anti-dead
        /// zone, which lifts every push, and the engine sends none.</summary>
        private static double PlaceOnAxis(short value)
            => value == 0 ? 0.5 : (value - (double)short.MinValue) / 65535.0;

        /// <summary>The boundary as Step 3 reads it, seen from the stick's
        /// offset center. The offsets are the page's percentages, in the frame
        /// the map was captured in.</summary>
        private static double[] BoundaryFromOffsetCenter(string map, double offsetX, double offsetY)
            => Common.StickBoundary.GetOrBuild(map,
                Common.Input.InputManager.CenterOffsetRaw(offsetX), Common.Input.InputManager.CenterOffsetRaw(offsetY));

        /// <summary>
        /// Processes both stick axes together through the shape-aware deadzone pipeline.
        /// Uses the same algorithms as Step3's ApplyDeadZone for preview consistency.
        /// <paramref name="speed"/> is the factor Step 3 puts on the pair at the
        /// end (ApplyKbmStickSpeed). The numbers and the dot take it too, and
        /// stop at a full push.
        /// </summary>
        private static (double visualX, double outputX, double visualY, double outputY)
            ProcessStickForPreview(
                double adjNormX, double adjNormY,
                double deadZoneX, double deadZoneY,
                double antiDeadZoneX, double antiDeadZoneY,
                double linear, double maxRangeX, double maxRangeY,
                double maxRangeXNeg, double maxRangeYNeg,
                string curveX, string curveY,
                DeadZoneShape shape,
                double[] boundaryLut = null,
                bool boundaryMapInInputFrame = false,
                double speed = 1.0)
        {
            // How much farther the dot goes for the speed. The pair stops at
            // the rim together, so a fast diagonal keeps its direction.
            double DotSpeed(double x, double y)
            {
                double reach = Math.Sqrt(x * x + y * y);
                return speed <= 1.0 || reach <= 0 ? speed : Math.Max(1.0, Math.Min(speed, 1.0 / reach));
            }

            // Convert to signed [-1, 1]. Step 3 clamps the axis after its
            // center offset, so the preview does as well.
            double sx = Math.Clamp((adjNormX - 0.5) * 2.0, -1.0, 1.0);
            double sy = Math.Clamp((adjNormY - 0.5) * 2.0, -1.0, 1.0);
            // #174: circular reshape BEFORE the dead zone, matching Step 3's
            // order, so the preview OUT dot shows the same warp the game gets.
            // The gamepad preview's sy is screen-down; the boundary map is
            // captured in the XInput up-positive frame, so flip Y around the
            // warp to query the map in its own frame (an asymmetric gate would
            // otherwise mirror about the X axis). The Extended path captures
            // and previews in the same raw.Axes frame, so its caller sets
            // boundaryMapInInputFrame to skip the flip (which would render an
            // asymmetric gate vertically mirrored there).
            if (boundaryLut != null)
            {
                if (boundaryMapInInputFrame)
                {
                    Common.StickBoundary.ReshapeUnit(ref sx, ref sy, boundaryLut);
                }
                else
                {
                    double wy = -sy;
                    Common.StickBoundary.ReshapeUnit(ref sx, ref wy, boundaryLut);
                    sy = -wy;
                }
            }
            double signX = Math.Sign(sx), signY = Math.Sign(sy);
            double magX = Math.Abs(sx), magY = Math.Abs(sy);
            double dzXn = deadZoneX / 100.0, dzYn = deadZoneY / 100.0;
            // Pick max range based on direction of input (mirrors Step3 pipeline).
            double mrXn = (sx >= 0 ? maxRangeX : maxRangeXNeg) / 100.0;
            // Max-range selection must ask the ENGINE's question. Step 3
            // picks on ny = axisY / 32768. On a gamepad that axis is negated,
            // so positive is up, and the two gamepad callers hand us
            // screen-down-positive Y (DeviceThumbLY = 1 - norm): their sy is
            // inverted relative to the engine's, and selecting on the bare sy
            // drew the OUT dot off the game's position whenever the two Y
            // ranges differed. The Extended caller previews in the raw.Axes
            // frame, positive down in both places, and says so via
            // boundaryMapInInputFrame, the same flag the boundary-map warp
            // above uses to decide whether to flip. X needs no equivalent:
            // DeviceThumbLX carries no flip.
            double engineSy = boundaryMapInInputFrame ? sy : -sy;
            double mrYn = (engineSy >= 0 ? maxRangeY : maxRangeYNeg) / 100.0;
            if (mrXn <= dzXn) mrXn = Math.Min(dzXn + 0.01, 1.0);
            if (mrYn <= dzYn) mrYn = Math.Min(dzYn + 0.01, 1.0);

            // ── Axial: cross-shaped DZ visualization ──
            if (shape == DeadZoneShape.Axial)
            {
                bool xInDz = magX < dzXn, yInDz = magY < dzYn;

                // Center rectangle (both in DZ) → dot at center.
                if (xInDz && yInDz)
                    return (0.5, 0.5, 0.5, 0.5);

                // Per-axis DZ gate + rescale (mirrors ApplySingleDeadZone).
                // Axial keeps the scalar floor by contract (#330): pairMag is
                // the axis's own post-curve value. The curve applies only
                // past the gate, mirroring the engine's order, so a curve
                // starting above zero previews zero at rest exactly as the
                // engine outputs zero.
                double remAx = xInDz ? 0 : Math.Min((magX - dzXn) / (mrXn - dzXn), 1.0);
                double remAy = yInDz ? 0 : Math.Min((magY - dzYn) / (mrYn - dzYn), 1.0);
                double remAxC = remAx > 0 ? StickConfigItem.ApplyCurve(remAx, curveX) : 0;
                double remAyC = remAy > 0 ? StickConfigItem.ApplyCurve(remAy, curveY) : 0;
                double oAx = PostDzForPreview(remAxC, antiDeadZoneX, linear, remAxC);
                double oAy = PostDzForPreview(remAyC, antiDeadZoneY, linear, remAyC);

                double outPosX = Math.Clamp(0.5 + signX * oAx * speed * 0.5, 0.0, 1.0);
                double outPosY = Math.Clamp(0.5 + signY * oAy * speed * 0.5, 0.0, 1.0);
                double dotAxial = DotSpeed(oAx, oAy);
                oAx *= dotAxial;
                oAy *= dotAxial;

                // Visual: each axis jumps to its DZ boundary, scales outward.
                // In the cross arms, the zeroed axis stays at center (snapped to axis).
                // In the corners, both jump to boundary.
                double visAx = xInDz ? 0.0 : dzXn + oAx * (1.0 - dzXn);
                double visAy = yInDz ? 0.0 : dzYn + oAy * (1.0 - dzYn);
                double visPosX = xInDz ? 0.5 : Math.Clamp(0.5 + signX * visAx * 0.5, 0.0, 1.0);
                double visPosY = yInDz ? 0.5 : Math.Clamp(0.5 + signY * visAy * 0.5, 0.0, 1.0);

                return (visPosX, outPosX, visPosY, outPosY);
            }

            // ── 2D shapes (Radial, Sloped, Hybrid) ──
            double remX, remY;
            switch (shape)
            {
                case DeadZoneShape.Radial:
                    Common.Input.InputManager.ComputeRadial(sx, sy, magX, magY, dzXn, dzYn, mrXn, mrYn, false, out remX, out remY);
                    break;
                case DeadZoneShape.ScaledRadial:
                    Common.Input.InputManager.ComputeRadial(sx, sy, magX, magY, dzXn, dzYn, mrXn, mrYn, true, out remX, out remY);
                    break;
                case DeadZoneShape.SlopedAxial:
                    Common.Input.InputManager.ComputeSloped(magX, magY, dzXn, dzYn, mrXn, mrYn, false, out remX, out remY);
                    break;
                case DeadZoneShape.SlopedScaledAxial:
                    Common.Input.InputManager.ComputeSloped(magX, magY, dzXn, dzYn, mrXn, mrYn, true, out remX, out remY);
                    break;
                case DeadZoneShape.Hybrid:
                    Common.Input.InputManager.ComputeHybrid(sx, sy, magX, magY, dzXn, dzYn, mrXn, mrYn, out remX, out remY, out signX, out signY);
                    break;
                default:
                    remX = magX; remY = magY;
                    break;
            }

            // Post-DZ: curve per axis (only past the deadzone gate, so an
            // authored curve starting above zero cannot re-open the rest
            // drift), then the pair-radial anti-deadzone floor (#330),
            // mirroring the engine's ApplyPostDeadZone ordering, including
            // its floor RAMP: the floor scales with the raw pair's
            // elliptical distance so the Sloped shapes' center pass-through
            // is attenuated instead of snapped at the ellipse boundary.
            double remCx = remX > 0 ? StickConfigItem.ApplyCurve(remX, curveX) : 0;
            double remCy = remY > 0 ? StickConfigItem.ApplyCurve(remY, curveY) : 0;
            double pairMag = Math.Sqrt(remCx * remCx + remCy * remCy);
            double rampFactor;
            if (dzXn <= 0 && dzYn <= 0)
                rampFactor = 1.0;
            else
            {
                const double dzEps = 1e-10;
                double gx = sx / Math.Max(dzXn, dzEps);
                double gy = sy / Math.Max(dzYn, dzEps);
                rampFactor = Math.Min(1.0, Math.Sqrt(gx * gx + gy * gy));
            }
            double outX = PostDzForPreview(remCx, antiDeadZoneX * rampFactor, linear, pairMag);
            double outY = PostDzForPreview(remCy, antiDeadZoneY * rampFactor, linear, pairMag);

            double outputPosX = Math.Clamp(0.5 + signX * outX * speed * 0.5, 0.0, 1.0);
            double outputPosY = Math.Clamp(0.5 + signY * outY * speed * 0.5, 0.0, 1.0);
            double dotSpeed = DotSpeed(outX, outY);
            outX *= dotSpeed;
            outY *= dotSpeed;
            double dotPosX = Math.Clamp(0.5 + signX * outX * 0.5, 0.0, 1.0);
            double dotPosY = Math.Clamp(0.5 + signY * outY * 0.5, 0.0, 1.0);

            // ── Shape-specific visual mapping ──
            // Principle: dot at center inside red zones, axis-constrained in yellow zones,
            // and jumps to zone boundary when exiting (never appears inside a colored zone).

            const double visEps = 1e-10;

            // ── Sloped Axial (non-scaled): output position directly ──
            // Natural boundary at wedge edge (raw magnitude ≈ effDz at boundary).
            if (shape == DeadZoneShape.SlopedAxial)
            {
                bool xZeroed = magX < dzXn * magY;
                bool yZeroed = magY < dzYn * magX;
                double visX = xZeroed ? 0.5 : dotPosX;
                double visY = yZeroed ? 0.5 : dotPosY;
                return (visX, outputPosX, visY, outputPosY);
            }

            // ── Sloped Scaled Axial: wedge boundary jump ──
            // Rescaled output starts from 0 — jump to wedge edge like Scaled Radial
            // jumps to circle edge.
            if (shape == DeadZoneShape.SlopedScaledAxial)
            {
                bool xZeroed = magX < dzXn * magY;
                bool yZeroed = magY < dzYn * magX;
                double visX, visY;
                if (xZeroed)
                    visX = 0.5;
                else
                {
                    double effDz = dzXn * magY;
                    double vis = effDz + outX * (1.0 - effDz);
                    visX = Math.Clamp(0.5 + signX * vis * 0.5, 0.0, 1.0);
                }
                if (yZeroed)
                    visY = 0.5;
                else
                {
                    double effDz = dzYn * magX;
                    double vis = effDz + outY * (1.0 - effDz);
                    visY = Math.Clamp(0.5 + signY * vis * 0.5, 0.0, 1.0);
                }
                return (visX, outputPosX, visY, outputPosY);
            }

            // ── Scaled Radial: radial boundary jump ──
            if (shape == DeadZoneShape.ScaledRadial)
            {
                double eDzX = Math.Max(dzXn, visEps), eDzY = Math.Max(dzYn, visEps);
                double edx = sx / eDzX, edy = sy / eDzY;
                if (edx * edx + edy * edy < 1.0)
                    return (0.5, outputPosX, 0.5, outputPosY);

                // DZ boundary radius in the direction of the stick.
                double rawMag = Math.Sqrt(magX * magX + magY * magY);
                if (rawMag < visEps)
                    return (0.5, outputPosX, 0.5, outputPosY);
                double ux = magX / rawMag, uy = magY / rawMag;
                double dxu = ux / eDzX, dyu = uy / eDzY;
                double dzR = 1.0 / Math.Sqrt(dxu * dxu + dyu * dyu);

                // Map output magnitude [0,max] → visual [dzR, 1] so dot starts at circle edge.
                double outMag = Math.Sqrt(outX * outX + outY * outY);
                double visMag = dzR + outMag * (1.0 - dzR);

                double visX = Math.Clamp(0.5 + signX * ux * visMag * 0.5, 0.0, 1.0);
                double visY = Math.Clamp(0.5 + signY * uy * visMag * 0.5, 0.0, 1.0);
                return (visX, outputPosX, visY, outputPosY);
            }

            // ── Hybrid: circle (red center) + wedge (yellow axis-snap) ──
            if (shape == DeadZoneShape.Hybrid)
            {
                double eDzX = Math.Max(dzXn, visEps), eDzY = Math.Max(dzYn, visEps);
                double edx = sx / eDzX, edy = sy / eDzY;
                if (edx * edx + edy * edy < 1.0)
                    return (0.5, outputPosX, 0.5, outputPosY);

                // DZ boundary radius in the direction of the stick.
                double rawMag = Math.Sqrt(magX * magX + magY * magY);
                if (rawMag < visEps)
                    return (0.5, outputPosX, 0.5, outputPosY);
                double ux = magX / rawMag, uy = magY / rawMag;
                double dxu = ux / eDzX, dyu = uy / eDzY;
                double dzR = 1.0 / Math.Sqrt(dxu * dxu + dyu * dyu);

                // Check wedge conditions from the sloped stage.
                Common.Input.InputManager.ComputeRadial(sx, sy, magX, magY, dzXn, dzYn, mrXn, mrYn,
                    true, out double srX, out double srY);
                bool xZeroed = srX < dzXn * srY;
                bool yZeroed = srY < dzYn * srX;

                if (xZeroed || yZeroed)
                {
                    // Wedge zone: zeroed axis at center, alive axis jumps to circle edge.
                    double visX = xZeroed ? 0.5
                        : Math.Clamp(0.5 + signX * (dzXn + outX * (1.0 - dzXn)) * 0.5, 0.0, 1.0);
                    double visY = yZeroed ? 0.5
                        : Math.Clamp(0.5 + signY * (dzYn + outY * (1.0 - dzYn)) * 0.5, 0.0, 1.0);
                    return (visX, outputPosX, visY, outputPosY);
                }

                // Free zone: radial boundary jump in stick direction.
                double outMag = Math.Sqrt(outX * outX + outY * outY);
                double visMag = dzR + outMag * (1.0 - dzR);
                double vfX = Math.Clamp(0.5 + signX * ux * visMag * 0.5, 0.0, 1.0);
                double vfY = Math.Clamp(0.5 + signY * uy * visMag * 0.5, 0.0, 1.0);
                return (vfX, outputPosX, vfY, outputPosY);
            }

            // ── Radial (non-scaled): output position directly ──
            // Natural boundary jump: raw magnitude at DZ edge ≈ DZ radius.
            return (dotPosX, outputPosX, dotPosY, outputPosY);
        }

        /// <summary>Preview twin of the engine's ApplyPostDeadZone (#330):
        /// input is the POST-CURVE remapped magnitude, and the anti-deadzone
        /// floors the pair magnitude radially, direction preserved, so the
        /// preview dot keeps matching what the game receives. pairMag equals
        /// the axis's own value on the Axial path (scalar legacy formula).
        /// The rest guard matches the engine: no deflection, no output.</summary>
        private static double PostDzForPreview(double remapped, double antiDeadZone, double linear, double pairMag)
        {
            if (remapped <= 0) return 0;
            // Clamped like the engine: the persisted field has no upper
            // bound and a value past 100 would diverge the radial rescale.
            double adzNorm = Math.Clamp(antiDeadZone / 100.0, 0.0, 1.0);
            double floored;
            if (adzNorm <= 0)
                floored = remapped;
            else if (pairMag <= remapped)
                floored = adzNorm + remapped * (1.0 - adzNorm);
            else if (pairMag >= 1.0)
                floored = remapped;
            else
                floored = remapped * ((adzNorm + pairMag * (1.0 - adzNorm)) / pairMag);
            double output = floored;
            if (linear > 0)
            {
                double lf = linear / 100.0;
                output = remapped * lf + floored * (1.0 - lf);
            }
            return output;
        }

        /// <summary>
        /// Updates the CurveEditor live input values for a stick config item.
        /// normX/normY are 0-1 normalized where 0.5 = center.
        /// CurveEditor handles the dot rendering internally.
        /// </summary>
        private static void UpdateStickCurveDots(StickConfigItem stick, double normX, double normY)
        {
            // Signed input for the CurveEditor LiveInput property
            double signedX = (normX - 0.5) * 2.0;
            double signedY = -((normY - 0.5) * 2.0);
            stick.LiveInputX = signedX;
            stick.LiveInputY = signedY;
        }

        private static void UpdateTriggerCurveDot(TriggerConfigItem trig, double inputNorm)
        {
            trig.LiveInputForCurve = Math.Clamp(inputNorm, 0, 1);
        }

        /// <summary>
        /// Applies the trigger processing pipeline (deadzone, max range, curve, anti-deadzone)
        /// to a raw 0–1 trigger value for preview display. Mirrors Step3's ApplyTriggerDeadZone.
        /// </summary>
        private static double ProcessTriggerForPreview(double rawNorm, TriggerConfigItem trig)
        {
            double t = Math.Clamp(rawNorm, 0, 1);
            double dz = trig.DeadZone / 100.0;
            double mr = trig.MaxRange / 100.0;
            if (mr <= dz) mr = dz + 0.01;

            // Zero-deflection guard mirrors the engine's ApplySingleDeadZone
            // (#330): with a zero deadzone the strict < below never fired and
            // a resting trigger previewed the anti-deadzone floor.
            if (t <= 0) return 0;
            if (t < dz) return 0;

            double remapped = Math.Min((t - dz) / (mr - dz), 1.0);
            double output = StickConfigItem.ApplyCurve(remapped, trig.SensitivityCurve);

            // Anti-deadzone: offset the output minimum
            double adz = trig.AntiDeadZone / 100.0;
            if (adz > 0)
                output = adz + output * (1.0 - adz);

            return Math.Clamp(output, 0, 1);
        }

        // ═══════════════════════════════════════════════
        //  Extended raw state snapshot (for custom Extended schematic view)
        // ═══════════════════════════════════════════════

        /// <summary>
        /// Latest RawHidState snapshot for custom Extended display.
        /// Updated at 30Hz alongside UpdateFromEngineState.
        /// </summary>
        public RawHidState RawHidOutputSnapshot { get; private set; }

        /// <summary>
        /// Latest KbmRawState snapshot for KBM preview display.
        /// Updated at 30Hz alongside UpdateFromEngineState.
        /// </summary>
        public KbmRawState KbmOutputSnapshot { get; set; }

        /// <summary>The lock lights Windows last set on the slot's virtual
        /// keyboard (HIDMaestro 1.12.0 HMKeyboardLeds: bit 0 Num Lock, 1 Caps
        /// Lock, 2 Scroll Lock), or -1 while it has none. A plain field the
        /// poll fills beside <see cref="KbmOutputSnapshot"/>, which the
        /// preview reads per frame.</summary>
        public int KbmKeyboardLeds { get; set; } = -1;

        /// <summary>
        /// Latest VrRawState snapshot for the VR preview (#49). Same plain
        /// auto-property contract as the KBM twin above: written by the
        /// 30 Hz push, polled by the view, no change notification.
        /// </summary>
        public VrRawState VrOutputSnapshot { get; set; }

        /// <summary>
        /// Stores the combined virtual-controller output for the Extended
        /// schematic preview. Writes <see cref="RawHidOutputSnapshot"/>
        /// only — does not touch <see cref="StickConfigs"/> or
        /// <see cref="TriggerConfigs"/>, since those are driven by the
        /// per-device <see cref="UpdateFromRawDeviceState"/> path so
        /// the per-stick / per-trigger debug tabs can show device-specific
        /// values without colliding with the schematic's combined view.
        /// Pre-split this method also wrote the StickConfigs/TriggerConfigs
        /// live values, which the per-device update path then overwrote on
        /// the same tick — leaving the schematic showing per-device data
        /// when a device was selected. Mirrors the Xbox split between
        /// <see cref="UpdateFromEngineState"/> (combined, schematic) and
        /// <see cref="UpdateDeviceState"/> (per-device, stick tab).
        /// </summary>
        // UI-side shadow of the last published raw snapshot. An idle
        // slot's combined output is byte-identical every tick, and the
        // unconditional raise re-armed a full schematic repaint at 30 Hz
        // (the preview views dirty on exactly this property name).
        // Identical content paints identical pixels, so skipping the
        // raise changes nothing visually.
        private short[] _lastRawAxes, _lastRawHwAxes;
        private uint[] _lastRawButtons;
        private int[] _lastRawPovs;
        private bool _hasLastRawSnapshot;

        private static bool ArrEq(short[] a, short[] b)
        {
            if (ReferenceEquals(a, b)) return true;
            if (a == null || b == null || a.Length != b.Length) return false;
            for (int i = 0; i < a.Length; i++) if (a[i] != b[i]) return false;
            return true;
        }
        private static bool ArrEq(uint[] a, uint[] b)
        {
            if (ReferenceEquals(a, b)) return true;
            if (a == null || b == null || a.Length != b.Length) return false;
            for (int i = 0; i < a.Length; i++) if (a[i] != b[i]) return false;
            return true;
        }
        private static bool ArrEq(int[] a, int[] b)
        {
            if (ReferenceEquals(a, b)) return true;
            if (a == null || b == null || a.Length != b.Length) return false;
            for (int i = 0; i < a.Length; i++) if (a[i] != b[i]) return false;
            return true;
        }
        private static void ShadowCopy(short[] src, ref short[] dst)
        {
            if (src == null) { dst = null; return; }
            if (dst == null || dst.Length != src.Length) dst = new short[src.Length];
            System.Array.Copy(src, dst, src.Length);
        }
        private static void ShadowCopy(uint[] src, ref uint[] dst)
        {
            if (src == null) { dst = null; return; }
            if (dst == null || dst.Length != src.Length) dst = new uint[src.Length];
            System.Array.Copy(src, dst, src.Length);
        }
        private static void ShadowCopy(int[] src, ref int[] dst)
        {
            if (src == null) { dst = null; return; }
            if (dst == null || dst.Length != src.Length) dst = new int[src.Length];
            System.Array.Copy(src, dst, src.Length);
        }

        public void UpdateFromRawHidState(RawHidState raw)
        {
            if (_hasLastRawSnapshot
                && ArrEq(raw.Axes, _lastRawAxes)
                && ArrEq(raw.HardwareAxes, _lastRawHwAxes)
                && ArrEq(raw.Buttons, _lastRawButtons)
                && ArrEq(raw.Povs, _lastRawPovs))
                return;
            ShadowCopy(raw.Axes, ref _lastRawAxes);
            ShadowCopy(raw.HardwareAxes, ref _lastRawHwAxes);
            ShadowCopy(raw.Buttons, ref _lastRawButtons);
            ShadowCopy(raw.Povs, ref _lastRawPovs);
            _hasLastRawSnapshot = true;

            RawHidOutputSnapshot = raw;
            OnPropertyChanged(nameof(RawHidOutputSnapshot));

            // Nintendo preview bridge: the SWITCHPRO 2D view reads the
            // Gamepad-shaped preview properties, but a Nintendo slot's
            // combined output is this raw state. Project it using the
            // switch-pro descriptor's fixed button order (the same order
            // MacroButtonNames.NintendoExtendedLabel documents: face
            // B A Y X at 0-3, L R 4-5, ZL ZR 6-7, Minus Plus 8-9, stick
            // clicks 10-11, Home 12, Capture 13; hat 0; axes LX LY RX RY).
            if (PreviewRidesRawSurface)
                UpdateNintendoPreviewFromRaw(raw);
        }

        private void UpdateNintendoPreviewFromRaw(RawHidState raw)
        {
            // Table-driven off the SAME wire table the mapping grid and the
            // click-to-record path use, so a profile whose order differs
            // cannot disagree with itself across the two directions. The
            // hardcoded index list this replaced was the original Pro
            // Controller's, and it lit the wrong art for eleven of the
            // Switch 2 Pro's twenty-one buttons.
            var table = Models2D.NintendoPreviewMap.ButtonTable(ProfileId);
            bool dpadOnButtons = false;
            for (int i = 0; i < table.Length; i++)
            {
                bool down = raw.IsButtonPressed(i);
                switch (table[i])
                {
                    case "ButtonA": ButtonA = down; break;
                    case "ButtonB": ButtonB = down; break;
                    case "ButtonX": ButtonX = down; break;
                    case "ButtonY": ButtonY = down; break;
                    case "LeftShoulder": LeftShoulder = down; break;
                    case "RightShoulder": RightShoulder = down; break;
                    // ZL / ZR are digital on the hardware; render a full pull.
                    case "LeftTrigger": LeftTrigger = down ? 1.0 : 0.0; break;
                    case "RightTrigger": RightTrigger = down ? 1.0 : 0.0; break;
                    case "ButtonBack": ButtonBack = down; break;
                    case "ButtonStart": ButtonStart = down; break;
                    case "LeftThumbButton": LeftThumbButton = down; break;
                    case "RightThumbButton": RightThumbButton = down; break;
                    case "ButtonGuide": ButtonGuide = down; break;
                    case "ButtonShare": ButtonShare = down; break;
                    case "ButtonC": ButtonC = down; break;
                    case "LeftPaddle": LeftPaddle = down; break;
                    case "RightPaddle": RightPaddle = down; break;
                    case "ButtonQuickAccess": ButtonQuickAccess = down; break;
                    case "Paddle1": Paddle1 = down; break;
                    case "Paddle2": Paddle2 = down; break;
                    case "Paddle3": Paddle3 = down; break;
                    case "Paddle4": Paddle4 = down; break;
                    case "LeftGrip": LeftGrip = down; break;
                    case "RightGrip": RightGrip = down; break;
                    case "LeftTouchpadClick": LeftTouchpadClick = down; break;
                    case "RightTouchpadClick":
                        RightTouchpadClick = down;
                        // One bit, two jobs. On the 2015 pad this click is
                        // ALSO the right stick button, which is how SDL
                        // reads it, so the stick lights with the pad instead
                        // of sitting dead while the pad is pressed.
                        if (Models2D.NintendoPreviewMap.FamilyOf(ProfileId)
                            == Models2D.NintendoPreviewMap.Family.SteamController)
                            RightThumbButton = down;
                        break;
                    case "DPadUp": DPadUp = down; dpadOnButtons = true; break;
                    case "DPadDown": DPadDown = down; dpadOnButtons = true; break;
                    case "DPadLeft": DPadLeft = down; dpadOnButtons = true; break;
                    case "DPadRight": DPadRight = down; dpadOnButtons = true; break;
                    case "LeftStickTouch": LeftStickTouch = down; break;
                    case "RightStickTouch": RightStickTouch = down; break;
                    case "LeftGripTouch": LeftGripTouch = down; break;
                    case "RightGripTouch": RightGripTouch = down; break;
                }
            }

            // Hat 0 in hundredths of degrees, -1 centered. A diagonal
            // lights both cardinals, matching how the gamepad path
            // renders D-pad combinations. Skipped when the profile spends
            // real buttons on the D-pad (Switch 2 Pro), where the loop
            // above already owns those four and the descriptor declares
            // no HID hat switch. The pad still HAS a D-pad, it just
            // reports it as four discrete buttons.
            if (!dpadOnButtons)
            {
                int pov = raw.Povs is { Length: > 0 } ? raw.Povs[0] : -1;
                DPadUp = pov >= 0 && (pov > 27000 || pov < 9000);
                DPadRight = pov > 0 && pov < 18000;
                DPadDown = pov > 9000 && pov < 27000;
                DPadLeft = pov > 18000 && pov < 36000;
            }

            // Raw axes are HID convention (positive = down); the preview's
            // Gamepad convention is positive = up on Y. Negate with the
            // short.MinValue guard.
            short Ax(int i) => raw.Axes != null && i < raw.Axes.Length ? raw.Axes[i] : (short)0;
            static short FlipY(short v) => v == short.MinValue ? short.MaxValue : (short)-v;
            // Axis slots come from the family's axis table: Nintendo packs
            // LX LY RX RY at 0..3, Valve interleaves the analog triggers as
            // LX LY LT RX RY RT.
            int axLX = Models2D.NintendoPreviewMap.AxisIndexOf(ProfileId, "LeftThumbAxisX");
            int axLY = Models2D.NintendoPreviewMap.AxisIndexOf(ProfileId, "LeftThumbAxisY");
            int axRX = Models2D.NintendoPreviewMap.AxisIndexOf(ProfileId, "RightThumbAxisX");
            int axRY = Models2D.NintendoPreviewMap.AxisIndexOf(ProfileId, "RightThumbAxisY");
            int axLT = Models2D.NintendoPreviewMap.AxisIndexOf(ProfileId, "LeftTrigger");
            int axRT = Models2D.NintendoPreviewMap.AxisIndexOf(ProfileId, "RightTrigger");
            RawThumbLX = Ax(axLX);
            RawThumbLY = FlipY(Ax(axLY));
            RawThumbRX = Ax(axRX);
            RawThumbRY = FlipY(Ax(axRY));
            // The raw surface stores a trigger BIPOLAR, rest at
            // short.MinValue and full pull at short.MaxValue, so the whole
            // travel rescales onto 0..1. Clamping at zero instead is the
            // same defect the Valve frame packers shipped and fixed: the
            // lower half of the pull read as zero, then the upper half
            // swept the whole fill.
            // The missing-array fallback is REST, not Ax's zero: zero is
            // the half-pulled midpoint of a bipolar trigger, the same reason
            // the packers' Trigger() falls back to 0 on ITS unsigned scale.
            double TrigAx(int i) => raw.Axes != null && i < raw.Axes.Length
                ? (raw.Axes[i] + 32768.0) / 65535.0 : 0;
            if (axLT >= 0) LeftTrigger = TrigAx(axLT);
            if (axRT >= 0) RightTrigger = TrigAx(axRT);

            // Normalized stick + raw trigger displays: with the engine-state
            // stomp gone (see UpdateFromEngineState), this bridge is the sole
            // writer of the whole preview surface for Nintendo slots. Same
            // formulas as the engine writer, applied to the flipped axes.
            static double NormAx(short v) => (v - (double)short.MinValue) / 65535.0;
            ThumbLX = NormAx(Ax(axLX));
            ThumbLY = 1.0 - NormAx(FlipY(Ax(axLY)));
            // Through the axis table, never a literal: the Valve wires
            // interleave the triggers, so the right stick sits at 3 and 4
            // where Nintendo packs it at 2 and 3. Hardcoded slots read the
            // left trigger as the right stick's X on every Valve slot.
            ThumbRX = NormAx(Ax(axRX));
            ThumbRY = 1.0 - NormAx(FlipY(Ax(axRY)));
            RawLeftTrigger = (ushort)Math.Round(LeftTrigger * 65535.0);
            RawRightTrigger = (ushort)Math.Round(RightTrigger * 65535.0);
        }

        /// <summary>
        /// Updates per-stick and per-trigger live values for the Extended
        /// stick/trigger debug tabs. Caller passes either the selected
        /// device's <c>RawHidOutputState</c> or, when no device is
        /// selected, the combined slot raw state as a fallback so the tabs
        /// always show something. Does NOT write
        /// <see cref="RawHidOutputSnapshot"/> — that field is owned by
        /// the schematic preview path.
        /// </summary>
        public void UpdateFromRawDeviceState(RawHidState raw)
        {
            // Sync stick config items from raw axes. Calibration capture and
            // the cold dot must read the PRE-tuning frame: raw.Axes has been
            // through center offset / reshape / deadzone / curve by the time
            // it reaches here, so sampling it made boundary calibration
            // capture its own output (progressively shrinking maps on
            // re-calibration). HardwareAxes is the producer's pre-tuning
            // snapshot; Axes stays the fallback for producers that don't
            // populate it.
            var hwAxes = raw.HardwareAxes ?? raw.Axes;
            foreach (var stick in StickConfigs)
            {
                bool hasX = stick.AxisXIndex >= 0 && hwAxes != null && stick.AxisXIndex < hwAxes.Length;
                bool hasY = stick.AxisYIndex >= 0 && hwAxes != null && stick.AxisYIndex < hwAxes.Length;

                if (hasX) stick.HardwareRawX = hwAxes[stick.AxisXIndex];
                if (hasY) stick.HardwareRawY = hwAxes[stick.AxisYIndex];

                double normX = hasX ? PlaceOnAxis(hwAxes[stick.AxisXIndex]) : 0.5;
                double normY = hasY ? PlaceOnAxis(hwAxes[stick.AxisYIndex]) : 0.5;

                // Cold input dot: raw hardware position, no offset (sibling of
                // the gamepad path in UpdateDeviceState). This path never wrote
                // RawPosX/Y, leaving Extended stick tabs with a frozen raw dot.
                if (hasX) stick.RawPosX = normX;
                if (hasY) stick.RawPosY = normY;

                var (vx, ox, vy, oy) = ProcessStickForPreview(
                    normX + stick.CenterOffsetX / 200.0,
                    // Added, where the gamepad path takes it away: this axis is
                    // positive downward, and Step 3 adds the offset to it.
                    normY + stick.CenterOffsetY / 200.0,
                    stick.DeadZoneX, stick.DeadZoneY,
                    stick.AntiDeadZoneX, stick.AntiDeadZoneY,
                    stick.Linear, stick.MaxRangeX, stick.MaxRangeY,
                    stick.MaxRangeXNeg, stick.MaxRangeYNeg,
                    stick.SensitivityCurveX, stick.SensitivityCurveY,
                    stick.DeadZoneShape,
                    // Empty for custom sticks 2+ (never calibrated), so this is a
                    // no-op there, matching the runtime's sticks-0/1-only warp.
                    BoundaryFromOffsetCenter(stick.BoundaryMap, stick.CenterOffsetX, stick.CenterOffsetY),
                    // Extended capture (HardwareRawX/Y) and this preview input
                    // share the raw.Axes frame; no screen-down flip applies.
                    boundaryMapInInputFrame: true);

                if (hasX) { stick.LiveX = vx; stick.RawX = (short)Math.Clamp((ox - 0.5) * 2.0 * 32767, short.MinValue, short.MaxValue); }
                if (hasY) { stick.LiveY = vy; stick.RawY = (short)Math.Clamp((0.5 - oy) * 2.0 * 32767, short.MinValue, short.MaxValue); }

                // normX/normY (pre-pipeline), NOT LiveX/LiveY: this feeds
                // the curve editor's live INPUT dot, and LiveX/LiveY were
                // just assigned the post-deadzone/curve OUTPUT, so the
                // Extended path drew the input dot at the output position.
                // Both gamepad callers pass DeviceThumb* raw norms
                // (round 34).
                UpdateStickCurveDots(stick, normX, normY);
            }

            // Sync trigger config items from raw axes
            foreach (var trig in TriggerConfigs)
            {
                // hwAxes, not raw.Axes: raw.Axes is already post-deadzone /
                // post-curve, so feeding it to ProcessTriggerForPreview
                // applied the pipeline TWICE and published a tuned value as
                // RawNorm / RawValue. The stick block above was fixed to read
                // HardwareAxes for exactly this reason; the trigger block was
                // left behind (round 34).
                if (trig.AxisIndex >= 0 && hwAxes != null && trig.AxisIndex < hwAxes.Length)
                {
                    // Trigger axes are signed short (-32768..32767), normalize to 0.0-1.0
                    double rawNorm = (hwAxes[trig.AxisIndex] - (double)short.MinValue) / 65535.0;
                    var processed = ProcessTriggerForPreview(rawNorm, trig);
                    trig.LiveValue = processed;
                    trig.RawNorm = rawNorm;
                    trig.RawValue = (ushort)Math.Clamp((int)(rawNorm * 65535), 0, 65535);
                    UpdateTriggerCurveDot(trig, rawNorm);
                }
            }
        }

        // ═══════════════════════════════════════════════
        //  MIDI raw state snapshot (for MIDI preview view)
        // ═══════════════════════════════════════════════

        public MidiRawState MidiOutputSnapshot { get; private set; }

        // Same change-detect as the raw snapshot: identical MIDI output
        // repaints identical pixels, so skip the raise (and the ~256-key
        // preview repaint it re-arms).
        private byte[] _lastMidiCc;
        private bool[] _lastMidiNotes;
        private bool _hasLastMidiSnapshot;

        private static bool ArrEq(byte[] a, byte[] b)
        {
            if (ReferenceEquals(a, b)) return true;
            if (a == null || b == null || a.Length != b.Length) return false;
            for (int i = 0; i < a.Length; i++) if (a[i] != b[i]) return false;
            return true;
        }
        private static bool ArrEq(bool[] a, bool[] b)
        {
            if (ReferenceEquals(a, b)) return true;
            if (a == null || b == null || a.Length != b.Length) return false;
            for (int i = 0; i < a.Length; i++) if (a[i] != b[i]) return false;
            return true;
        }

        public void UpdateFromMidiRawState(MidiRawState raw)
        {
            if (_hasLastMidiSnapshot
                && ArrEq(raw.CcValues, _lastMidiCc)
                && ArrEq(raw.Notes, _lastMidiNotes))
                return;
            if (raw.CcValues == null) _lastMidiCc = null;
            else
            {
                if (_lastMidiCc == null || _lastMidiCc.Length != raw.CcValues.Length)
                    _lastMidiCc = new byte[raw.CcValues.Length];
                System.Array.Copy(raw.CcValues, _lastMidiCc, raw.CcValues.Length);
            }
            if (raw.Notes == null) _lastMidiNotes = null;
            else
            {
                if (_lastMidiNotes == null || _lastMidiNotes.Length != raw.Notes.Length)
                    _lastMidiNotes = new bool[raw.Notes.Length];
                System.Array.Copy(raw.Notes, _lastMidiNotes, raw.Notes.Length);
            }
            _hasLastMidiSnapshot = true;

            MidiOutputSnapshot = raw;
            OnPropertyChanged(nameof(MidiOutputSnapshot));
        }

        public void RefreshCommands()
        {
            _testRumbleCommand?.NotifyCanExecuteChanged();
            _soundTestCommand?.NotifyCanExecuteChanged();
            _testLeftImpulseTriggerCommand?.NotifyCanExecuteChanged();
            _testRightImpulseTriggerCommand?.NotifyCanExecuteChanged();
            _removeMacroCommand?.NotifyCanExecuteChanged();
            _copySettingsCommand?.NotifyCanExecuteChanged();
            _pasteSettingsCommand?.NotifyCanExecuteChanged();
            _copyFromCommand?.NotifyCanExecuteChanged();
            _mapAllCommand?.NotifyCanExecuteChanged();
        }
    }
}
