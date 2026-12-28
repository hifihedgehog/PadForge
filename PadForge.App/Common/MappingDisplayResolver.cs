using PadForge.Engine;
using PadForge.Engine.Data;
using PadForge.Resources.Strings;
using PadForge.ViewModels;

namespace PadForge.Common
{
    /// <summary>
    /// Resolves mapping descriptors (e.g., "Axis 0", "Button 65", "POV 0 Up")
    /// to human-readable display text using device object metadata and localization.
    /// Also builds the available input choices list for the mapping dropdown.
    ///
    /// Extracted from InputService to separate presentation logic from engine state management.
    /// </summary>
    internal static class MappingDisplayResolver
    {
        /// <summary>
        /// Resolves the source descriptor of a mapping to a human-friendly display name
        /// using the device's object metadata.
        /// </summary>
        internal static void ResolveDisplayText(MappingItem mapping, UserDevice ud)
        {
            if (mapping == null || string.IsNullOrEmpty(mapping.SourceDescriptor))
                return;

            // "Motion Lean L" (#199) resolves contextually by device (Nunchuk /
            // left Joy-Con), in BOTH naming modes, so it sits above the
            // raw-numbered early return: Wii remotes are raw-numbered class and
            // they are exactly where this label matters.
            // Aux shake (#364): contextual label, same C10 rule as the
            // lean arm below (without a display arm the row renders the
            // raw internal literal).
            if (PadForge.Engine.Common.Mapping.SourceCoercion.IsMotionShakeAuxDescriptor(mapping.SourceDescriptor))
            {
                mapping.SetResolvedSourceText(ResolveMotionShakeAuxName(ud));
                return;
            }
            if (PadForge.Engine.Common.Mapping.SourceCoercion.IsMotionLeanAuxDescriptor(mapping.SourceDescriptor))
            {
                mapping.SetResolvedSourceText(ResolveMotionLeanAuxName(ud));
                return;
            }
            if (PadForge.Engine.Data.MappingSetMigrator.IsMotionAccelAuxDescriptor(mapping.SourceDescriptor))
            {
                mapping.SetResolvedSourceText(ResolveMotionAccelAuxName(ud));
                return;
            }
            // "Motion Gyro L" (#252): the gyro twin of the row above. The
            // aux gyro is Joy-Con-pair-only (no Nunchuk gyro exists), so
            // the label is fixed rather than contextual (audit 2026-07-25,
            // C10: without this arm the row rendered the raw literal).
            if (PadForge.Engine.Data.MappingSetMigrator.IsMotionGyroAuxDescriptor(mapping.SourceDescriptor))
            {
                mapping.SetResolvedSourceText(Strings.Instance.Mapping_MotionGyroAux);
                return;
            }

            // Abstract "Gamepad ..." family (issue #9): device-agnostic
            // semantic names that resolve without device-object metadata, so
            // they sit above the raw-numbered / DeviceObjects paths. The load
            // keeps Invert and Half as the legacy I/H prefix on the descriptor
            // (an imported stick ring arrives as "HGamepad LeftStickRing"), so
            // the prefix comes off first and its label goes back on after, as
            // in the family block below. A row bound to a controller reads as
            // that controller's picker group does: a stick ring without the
            // prefix, and an abstract name stored with the controller by the
            // controller's own name for the same read.
            {
                string gamepadDescriptor = mapping.SourceDescriptor;
                string gamepadPrefix = SplitLegacyPrefix(ref gamepadDescriptor);
                string gamepadText = (ud == null ? null : ResolvePinnedAliasText(gamepadDescriptor, ud))
                    ?? ResolveGamepadText(gamepadDescriptor, anyDevice: ud == null);
                if (gamepadText != null)
                {
                    if (gamepadPrefix.Length > 0)
                    {
                        string prefixLabel = ResolvePrefixLabel(gamepadPrefix);
                        if (!string.IsNullOrEmpty(prefixLabel))
                            gamepadText = $"{prefixLabel} {gamepadText}";
                    }
                    mapping.SetResolvedSourceText(gamepadText);
                    return;
                }
            }

            // Bundled motion-passthrough descriptors don't depend on
            // device-objects metadata. They are protocol-level markers
            // that always resolve to a fixed localized name.
            {
                string md = mapping.SourceDescriptor;
                if (md.StartsWith("Motion ", System.StringComparison.Ordinal))
                {
                    var si = Strings.Instance;
                    string sub = md.Substring(7).Trim();
                    if (sub.Equals("Gyro",  System.StringComparison.OrdinalIgnoreCase))
                        { mapping.SetResolvedSourceText(si.Mapping_MotionGyro); return; }
                    if (sub.Equals("Accel", System.StringComparison.OrdinalIgnoreCase))
                        { mapping.SetResolvedSourceText(si.Mapping_MotionAccel); return; }
                    if (sub.Equals("Lean",  System.StringComparison.OrdinalIgnoreCase))
                        { mapping.SetResolvedSourceText(si.Mapping_MotionLean); return; }
                    return;
                }
            }

            // Device-independent touchpad / gyro families: resolve without
            // device-object metadata so imported empty-guid rows (#9, owner
            // report 2026-07-13) don't fall back to the raw 0-based
            // descriptor while their own dropdown shows the localized picker
            // entry. With no device context there is no single-pad case to
            // shorten for, so the any-device naming carries the 1-based pad
            // prefix everywhere, mirroring BuildDeviceAgnosticChoices.
            // Concrete-device rows keep the per-device shortening (bare
            // pad-0 click).
            {
                string t = mapping.SourceDescriptor;
                string tPrefix = SplitLegacyPrefix(ref t);
                if (t.StartsWith("Touchpad", System.StringComparison.Ordinal)
                    || t.StartsWith("Gyro ", System.StringComparison.Ordinal)
                    || t.StartsWith("Menu ", System.StringComparison.Ordinal)
                    || t.StartsWith("Mouse Gesture ", System.StringComparison.Ordinal)
                    // A mouse's travel (#600) has the picker's two names.
                    || PadForge.Engine.Common.Mapping.SourceCoercion.IsMouseTravelDescriptor(t)
                    // #241: route NFC to the friendly resolver. The numeric
                    // token-2 path below would leave the raw descriptor on the
                    // chip.
                    || PadForge.Engine.Common.Mapping.SourceCoercion.IsNfcTagDescriptor(t)
                    || PadForge.Engine.Common.Mapping.SourceCoercion.IsVoicePhraseDescriptor(t)
                    || PadForge.Engine.Common.Mapping.SourceCoercion.IsFlickStickDescriptor(t)
                    // Analog keys (#468) resolve by code, no device objects.
                    || PadForge.Engine.Common.Mapping.SourceCoercion.IsAnalogKeyDescriptor(t))
                {
                    string fam = ResolveDescriptorText(t, null, padPrefixAlways: ud == null);
                    if (fam != null)
                    {
                        if (!string.IsNullOrEmpty(tPrefix))
                        {
                            string prefixLabel = ResolvePrefixLabel(tPrefix);
                            if (!string.IsNullOrEmpty(prefixLabel))
                                fam = $"{prefixLabel} {fam}";
                        }
                        mapping.SetResolvedSourceText(fam);
                    }
                    return;
                }
            }

            // Raw-numbered naming runs AFTER the named families above, not
            // before them. ResolveRawNumberedText only knows button / axis /
            // slider / pov and echoes anything else verbatim, so running it
            // first meant a device whose CapType is not on the exclusion list
            // (a PTP touchpad, a MIDI endpoint) displayed its internal 0-based
            // string, "Touchpad 0 Tap", while its own picker offered the
            // localized 1-based entry. That is exactly what the family block
            // above says it exists to prevent, and it was unreachable for the
            // device classes that needed it most. Buttons and axes still land
            // here: they match none of the family prefixes.
            if (ud != null && UseRawNumberedNaming(ud))
            {
                string resolved = ResolveRawNumberedText(mapping.SourceDescriptor);
                if (resolved != null)
                    mapping.SetResolvedSourceText(resolved);
                return;
            }

            var objects = ud?.DeviceObjects;
            if (objects == null || objects.Length == 0)
                return;

            string s = mapping.SourceDescriptor;
            string prefix = SplitLegacyPrefix(ref s);

            string[] parts = s.Split(' ', System.StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 2 || !int.TryParse(parts[1], out int index))
                return;

            string typeName = parts[0].ToLowerInvariant();

            for (int i = 0; i < objects.Length; i++)
            {
                var obj = objects[i];
                if (obj.InputIndex != index)
                    continue;

                bool match = typeName switch
                {
                    "button" => obj.IsButton,
                    "axis" => obj.IsAxis && !obj.IsSlider,
                    "slider" => obj.IsSlider,
                    "pov" => obj.IsPov,
                    _ => false
                };

                if (match && !string.IsNullOrEmpty(obj.Name))
                {
                    string display = LocalizeObjectName(obj.Name);

                    if (typeName == "pov" && parts.Length >= 3)
                    {
                        string dir = ResolvePovDirection(parts[2]);
                        display = obj.Name == "D-Pad"
                            ? $"{display} {dir}"
                            : string.Format(Strings.Instance.Mapping_POV_Format, index, dir);
                    }

                    if (!string.IsNullOrEmpty(prefix))
                    {
                        string prefixLabel = ResolvePrefixLabel(prefix);
                        if (!string.IsNullOrEmpty(prefixLabel))
                            display = $"{prefixLabel} {display}";
                    }
                    mapping.SetResolvedSourceText(display);
                    return;
                }
            }
        }

        /// <summary>
        /// Resolves the negative-direction descriptor to a human-friendly display name.
        /// </summary>
        internal static void ResolveNegDisplayText(MappingItem mapping, UserDevice ud)
        {
            if (mapping == null || string.IsNullOrEmpty(mapping.NegSourceDescriptor))
                return;

            // Device-independent touchpad / gyro families: same delegation
            // the primary-side resolver applies, so an empty-guid neg source
            // renders the picker's naming instead of the raw descriptor.
            //
            // ORDER MATTERS, and this block now sits where its primary-side
            // twin sits: ABOVE the raw-numbered early return. It used to sit
            // below, so on a raw-numbered device the early return took every
            // neg descriptor first and these families never got their
            // contextual label. The primary resolver's own note says why that
            // is wrong: raw-numbered devices, Wii remotes above all, are
            // exactly where these labels matter.
            {
                string t = mapping.NegSourceDescriptor;
                string tPrefix = SplitLegacyPrefix(ref t);
                if (t.StartsWith("Touchpad", System.StringComparison.Ordinal)
                    || t.StartsWith("Gyro ", System.StringComparison.Ordinal)
                    || t.StartsWith("Menu ", System.StringComparison.Ordinal)
                    || t.StartsWith("Mouse Gesture ", System.StringComparison.Ordinal)
                    // A mouse's travel (#600) has the picker's two names.
                    || PadForge.Engine.Common.Mapping.SourceCoercion.IsMouseTravelDescriptor(t)
                    // #241: route NFC to the friendly resolver. The numeric
                    // token-2 path below would leave the raw descriptor on the
                    // chip.
                    || PadForge.Engine.Common.Mapping.SourceCoercion.IsNfcTagDescriptor(t)
                    || PadForge.Engine.Common.Mapping.SourceCoercion.IsVoicePhraseDescriptor(t)
                    || PadForge.Engine.Common.Mapping.SourceCoercion.IsFlickStickDescriptor(t)
                    // Analog keys (#468) resolve by code, no device objects.
                    || PadForge.Engine.Common.Mapping.SourceCoercion.IsAnalogKeyDescriptor(t))
                {
                    string fam = ResolveDescriptorText(t, null, padPrefixAlways: ud == null);
                    if (fam != null)
                    {
                        if (!string.IsNullOrEmpty(tPrefix))
                        {
                            string prefixLabel = ResolvePrefixLabel(tPrefix);
                            if (!string.IsNullOrEmpty(prefixLabel))
                                fam = $"{prefixLabel} {fam}";
                        }
                        mapping.SetResolvedNegText(fam);
                    }
                    return;
                }
            }

            // Raw-numbered naming, now BELOW the family block rather than above
            // it, matching the primary-side resolver's order.
            if (ud != null && UseRawNumberedNaming(ud))
            {
                string resolved = ResolveRawNumberedText(mapping.NegSourceDescriptor);
                if (resolved != null)
                    mapping.SetResolvedNegText(resolved);
                return;
            }

            var objects = ud?.DeviceObjects;
            if (objects == null || objects.Length == 0)
                return;

            string resolved2 = ResolveDescriptorText(mapping.NegSourceDescriptor, objects);
            if (resolved2 != null)
                mapping.SetResolvedNegText(resolved2);
        }

        /// <summary>The name of an input that is stored to be pressed (an
        /// Only While, the gyro's Activation Button and their like), read
        /// without its device: "Axis 0" for a stick that is stored as
        /// "HAxis 0". The letter that says which way the input is pressed is
        /// no part of its name. Empty for no input.</summary>
        internal static string PressedInputText(string descriptor)
        {
            if (string.IsNullOrEmpty(descriptor)) return string.Empty;
            string input = PadForge.Engine.Common.Mapping.SourceCoercion.StripLegacyPrefix(descriptor, out _, out _);
            return ResolveDescriptorText(input, System.Array.Empty<DeviceObjectItem>(), padPrefixAlways: true) ?? input;
        }

        /// <summary>
        /// Resolves a descriptor string to a human-readable name using device object metadata.
        /// Returns null if no match found. <paramref name="padPrefixAlways"/>
        /// selects the any-device naming for the touchpad families (every
        /// label carries the 1-based pad prefix, matching
        /// BuildDeviceAgnosticChoices). False keeps the per-device
        /// shortening (bare pad-0 click, noun-wrapped pad-0 stick channels).
        /// </summary>
        internal static string ResolveDescriptorText(string descriptor, DeviceObjectItem[] objects, bool padPrefixAlways = false)
        {
            var bounded = PadForge.Engine.Common.Mapping.BoundedReads.Parse(descriptor);
            if (bounded != null) return BoundedReadText(bounded, objects, padPrefixAlways);

            string s = descriptor;
            string prefix = SplitLegacyPrefix(ref s);

            // "Menu {id} Item {k}" (#9 B-17): a radial / touch menu cell's
            // hover-commit fire. The label keeps the RAW cell index (the
            // serialized touch_menu_button_{k} identity, matching the
            // menu editor). Renumbering for display would re-create
            // the #196 off-by-one trap.
            if (PadForge.Engine.Common.Mapping.SourceCoercion.TryParseMenuItem(
                    s, out int chipMenuId, out int chipMenuItem))
            {
                return prefix + string.Format(
                    Strings.Instance.Mapping_MenuItem_Format, chipMenuId, chipMenuItem);
            }

            // "Analog Key N" (#468): the key's name, the picker's label.
            if (PadForge.Engine.Common.Mapping.SourceCoercion.TryParseAnalogKey(s, out int analogCode))
                return prefix + AnalogKeyDisplayName(analogCode);

            // Touchpad descriptors → localized display names. Mirrors the
            // picker (AddTouchpadRawChoices): per-finger axes spell out pad
            // and finger explicitly ("Touchpad 1 Finger 1 X", 1-based for
            // display, 0-based in the descriptor). The click is a single
            // SDL button with no numbering.
            if (s.StartsWith("Touchpad", System.StringComparison.Ordinal))
            {
                var si = Strings.Instance;
                var tp = s.Split(' ', System.StringSplitOptions.RemoveEmptyEntries);
                // "Touchpad {pad} Click {window}" (v18): the windowed click
                // MUST render its window. This form used to fall into the
                // plain-click branch below, so a Left-half-only click chip
                // read as the whole-pad click (audit 2026-07-17 G2).
                if (tp.Length == 4 && tp[2].Equals("Click", System.StringComparison.OrdinalIgnoreCase))
                {
                    string w = TouchpadWindowPhrase(tp[3]);
                    if (w == null) return null;
                    string clickLabel = si.Mapping_TouchpadClick + " (" + w + ")";
                    if (int.TryParse(tp[1], out int cwPad) && (padPrefixAlways || cwPad > 0))
                        clickLabel = string.Format(si.Mapping_TouchpadGesture_PadPrefix_Format, cwPad + 1, clickLabel);
                    return prefix + clickLabel;
                }
                // "Touchpad {pad} Click" → the pad-0 click is the single SDL
                // click button and stays unnumbered on a concrete device. A
                // pad-1+ click (Steam Controller era imports) and any click
                // in the any-device context carry the 1-based pad prefix so
                // the chip reads exactly like its picker entry. Exactly 3
                // tokens: the 4-token windowed form resolved above.
                if (tp.Length == 3 && tp[2].Equals("Click", System.StringComparison.OrdinalIgnoreCase))
                {
                    string clickLabel = si.Mapping_TouchpadClick;
                    if (int.TryParse(tp[1], out int cPad) && (padPrefixAlways || cPad > 0))
                        clickLabel = string.Format(si.Mapping_TouchpadGesture_PadPrefix_Format, cPad + 1, clickLabel);
                    return prefix + clickLabel;
                }
                // "Touchpad {pad} Finger {finger} {X|Y|Down}" → explicit axis.
                // Six-part forms are the region-windowed variants: the #9
                // B-1 Left/Right halves keep their dedicated half-marked
                // formats, and the v18 tokens (Upper / Lower, the diamond
                // quadrants) render as the whole-pad label plus a window
                // parenthetical. Seven-part forms are the v18 composed
                // "Down {quadrant} {Left|Right}" windows. Both used to
                // resolve null and fall back to the raw 0-based chip
                // (audit 2026-07-17 G2).
                if (tp.Length >= 5 && tp.Length <= 7 && int.TryParse(tp[1], out int padIdx)
                    && tp[2].Equals("Finger", System.StringComparison.OrdinalIgnoreCase)
                    && int.TryParse(tp[3], out int fingerIdx))
                {
                    // Finger ring (v26): the edge-ring pair read, whole-pad
                    // or windowed to a half. Windows render as the standard
                    // parenthetical.
                    if (tp[4].Equals("Ring", System.StringComparison.OrdinalIgnoreCase))
                    {
                        if (tp.Length == 7) return null;
                        string ringWindow = "";
                        if (tp.Length == 6)
                        {
                            string rw = TouchpadWindowPhrase(tp[5]);
                            if (rw == null) return null;
                            ringWindow = " (" + rw + ")";
                        }
                        return prefix + string.Format(si.Mapping_TouchpadFingerRing_Format,
                            padIdx + 1, fingerIdx + 1) + ringWindow;
                    }
                    string fmt;
                    string windowSuffix = "";
                    if (tp.Length == 7)
                    {
                        // Composed quadrant-in-half, "Down North Left":
                        // valid on Down only, quadrant token then a
                        // horizontal half (SourceCoercion.ComposeTouchpadWindow).
                        if (!tp[4].Equals("Down", System.StringComparison.OrdinalIgnoreCase)
                            || !IsTouchpadQuadrantToken(tp[5])
                            || (!tp[6].Equals("Left", System.StringComparison.Ordinal)
                                && !tp[6].Equals("Right", System.StringComparison.Ordinal)))
                            return null;
                        fmt = si.Mapping_TouchpadFingerTouch_Format;
                        windowSuffix = " (" + TouchpadWindowPhrase(tp[5]) + ", " + TouchpadWindowPhrase(tp[6]) + ")";
                    }
                    else if (tp.Length == 6)
                    {
                        bool left = tp[5].Equals("Left", System.StringComparison.OrdinalIgnoreCase);
                        bool right = tp[5].Equals("Right", System.StringComparison.OrdinalIgnoreCase);
                        bool pressure = tp[4].Equals("Pressure", System.StringComparison.OrdinalIgnoreCase);
                        if ((left || right) && !pressure)
                        {
                            fmt =
                                  tp[4].Equals("X",    System.StringComparison.OrdinalIgnoreCase) ? (left ? si.Mapping_TouchpadFingerXLeft_Format : si.Mapping_TouchpadFingerXRight_Format)
                                : tp[4].Equals("Y",    System.StringComparison.OrdinalIgnoreCase) ? (left ? si.Mapping_TouchpadFingerYLeft_Format : si.Mapping_TouchpadFingerYRight_Format)
                                : tp[4].Equals("Down", System.StringComparison.OrdinalIgnoreCase) ? (left ? si.Mapping_TouchpadFingerTouchLeft_Format : si.Mapping_TouchpadFingerTouchRight_Format)
                                : null;
                        }
                        else
                        {
                            // Windowed Pressure (#239) renders EVERY zone token
                            // as the parenthetical, the horizontal halves
                            // included (no dedicated half-marked Pressure
                            // formats exist), and additionally accepts the
                            // pressure-only Center zone of the exclusive
                            // five-zone DS3-sim layout. X / Y / Down keep the
                            // v18 window vocabulary.
                            string w = pressure ? TouchpadPressureZonePhrase(tp[5]) : TouchpadWindowPhrase(tp[5]);
                            if (w == null) return null;
                            fmt =
                                  tp[4].Equals("X",    System.StringComparison.OrdinalIgnoreCase) ? si.Mapping_TouchpadFingerX_Format
                                : tp[4].Equals("Y",    System.StringComparison.OrdinalIgnoreCase) ? si.Mapping_TouchpadFingerY_Format
                                : tp[4].Equals("Down", System.StringComparison.OrdinalIgnoreCase) ? si.Mapping_TouchpadFingerTouch_Format
                                : pressure ? si.Mapping_TouchpadFingerPressure_Format
                                : null;
                            windowSuffix = " (" + w + ")";
                        }
                    }
                    else
                    {
                        fmt =
                              tp[4].Equals("X",        System.StringComparison.OrdinalIgnoreCase) ? si.Mapping_TouchpadFingerX_Format
                            : tp[4].Equals("Y",        System.StringComparison.OrdinalIgnoreCase) ? si.Mapping_TouchpadFingerY_Format
                            : tp[4].Equals("Down",     System.StringComparison.OrdinalIgnoreCase) ? si.Mapping_TouchpadFingerTouch_Format
                            : tp[4].Equals("Pressure", System.StringComparison.OrdinalIgnoreCase) ? si.Mapping_TouchpadFingerPressure_Format
                            : null;
                    }
                    if (fmt == null) return null;
                    return prefix + string.Format(fmt, padIdx + 1, fingerIdx + 1) + windowSuffix;
                }
                // "Touchpad {pad} Pointer {X|Y}[ Left|Right]" → the absolute
                // pointer (#9 B-15). Same 1-based pad numbering and half-
                // window formats as the Finger family. MUST run before the
                // gesture fallback below or "Pointer" would parse as a
                // gesture name and resolve to null.
                if (tp.Length >= 4 && tp.Length <= 5 && int.TryParse(tp[1], out int ptrPad)
                    && tp[2].Equals("Pointer", System.StringComparison.OrdinalIgnoreCase))
                {
                    string fmt;
                    string ptrWindowSuffix = "";
                    if (tp.Length == 5)
                    {
                        bool left = tp[4].Equals("Left", System.StringComparison.OrdinalIgnoreCase);
                        bool right = tp[4].Equals("Right", System.StringComparison.OrdinalIgnoreCase);
                        if (left || right)
                        {
                            fmt =
                                  tp[3].Equals("X", System.StringComparison.OrdinalIgnoreCase) ? (left ? si.Mapping_TouchpadPointerXLeft_Format : si.Mapping_TouchpadPointerXRight_Format)
                                : tp[3].Equals("Y", System.StringComparison.OrdinalIgnoreCase) ? (left ? si.Mapping_TouchpadPointerYLeft_Format : si.Mapping_TouchpadPointerYRight_Format)
                                : null;
                        }
                        else
                        {
                            // v18 window tokens on the pointer render as the
                            // whole-pad label plus the window parenthetical,
                            // the Finger family's rule.
                            string w = TouchpadWindowPhrase(tp[4]);
                            if (w == null) return null;
                            fmt =
                                  tp[3].Equals("X", System.StringComparison.OrdinalIgnoreCase) ? si.Mapping_TouchpadPointerX_Format
                                : tp[3].Equals("Y", System.StringComparison.OrdinalIgnoreCase) ? si.Mapping_TouchpadPointerY_Format
                                : null;
                            ptrWindowSuffix = " (" + w + ")";
                        }
                    }
                    else
                    {
                        fmt =
                              tp[3].Equals("X", System.StringComparison.OrdinalIgnoreCase) ? si.Mapping_TouchpadPointerX_Format
                            : tp[3].Equals("Y", System.StringComparison.OrdinalIgnoreCase) ? si.Mapping_TouchpadPointerY_Format
                            : null;
                    }
                    if (fmt == null) return null;
                    return prefix + string.Format(fmt, ptrPad + 1) + ptrWindowSuffix;
                }
                // "Touchpad {pad} {GestureName}" → localized gesture label.
                // Same naming the picker builds via AddTouchpadGestureChoices.
                // padPrefixAlways (the any-device context) wraps pad 0 too,
                // matching BuildDeviceAgnosticChoices. The per-device context
                // has no pad count on this reverse path, so pad 0 stays
                // unwrapped and pads past the first always carry the prefix.
                if (tp.Length >= 3 && int.TryParse(tp[1], out int gPadIdx))
                {
                    string gestureName = string.Join(" ", tp, 2, tp.Length - 2);
                    string label = ResolveTouchpadGestureLabel(si, gestureName);
                    if (label == null) return null;
                    // Stick / D-pad channel names always carry the
                    // "Touchpad" noun so they can't be confused with the
                    // gamepad's physical sticks, mirroring the picker's
                    // StickWrap policy.
                    bool stickChannel = gestureName is "StickX" or "StickY"
                        or "DPadUp" or "DPadRight" or "DPadDown" or "DPadLeft";
                    if (padPrefixAlways || gPadIdx > 0)
                        label = string.Format(si.Mapping_TouchpadGesture_PadPrefix_Format, gPadIdx + 1, label);
                    else if (stickChannel)
                        label = string.Format(si.Mapping_TouchpadGesture_SinglePadNoun_Format, label);
                    return prefix + label;
                }
                return null;
            }

            // Gyro descriptors → localized display names. The gravity-lean
            // pair (v26) shares the prefix but is its own family.
            if (s.StartsWith("Gyro ", System.StringComparison.Ordinal))
            {
                var si = Strings.Instance;
                string axis = s.Substring(5).Trim();
                // Aux rate family (#252) before the primary axis names: the
                // left Joy-Con of a pair. Labeled with its own strings so
                // the picker never shows two identical "Gyro Pitch" rows.
                if (axis.StartsWith("L ", System.StringComparison.OrdinalIgnoreCase))
                {
                    string auxAxis = axis.Substring(2).Trim();
                    if (auxAxis.Equals("Pitch", System.StringComparison.OrdinalIgnoreCase)) return prefix + si.Mapping_GyroAuxPitch;
                    if (auxAxis.Equals("Yaw",   System.StringComparison.OrdinalIgnoreCase)) return prefix + si.Mapping_GyroAuxYaw;
                    if (auxAxis.Equals("Roll",  System.StringComparison.OrdinalIgnoreCase)) return prefix + si.Mapping_GyroAuxRoll;
                    if (auxAxis.Equals("Horizontal", System.StringComparison.OrdinalIgnoreCase)) return prefix + si.Mapping_GyroAuxHorizontal;
                    return null;
                }
                // Explicit right-half family (#271 item 6), the L block's twin.
                if (axis.StartsWith("R ", System.StringComparison.OrdinalIgnoreCase))
                {
                    string rAxis = axis.Substring(2).Trim();
                    if (rAxis.Equals("Pitch", System.StringComparison.OrdinalIgnoreCase)) return prefix + si.Mapping_GyroRPitch;
                    if (rAxis.Equals("Yaw",   System.StringComparison.OrdinalIgnoreCase)) return prefix + si.Mapping_GyroRYaw;
                    if (rAxis.Equals("Roll",  System.StringComparison.OrdinalIgnoreCase)) return prefix + si.Mapping_GyroRRoll;
                    if (rAxis.Equals("Horizontal", System.StringComparison.OrdinalIgnoreCase)) return prefix + si.Mapping_GyroRHorizontal;
                    return null;
                }
                if (axis.Equals("Pitch",      System.StringComparison.OrdinalIgnoreCase)) return prefix + si.Mapping_GyroPitch;
                if (axis.Equals("Yaw",        System.StringComparison.OrdinalIgnoreCase)) return prefix + si.Mapping_GyroYaw;
                if (axis.Equals("Roll",       System.StringComparison.OrdinalIgnoreCase)) return prefix + si.Mapping_GyroRoll;
                if (axis.Equals("Horizontal", System.StringComparison.OrdinalIgnoreCase)) return prefix + si.Mapping_GyroHorizontal;
                if (axis.Equals("Lean X",     System.StringComparison.OrdinalIgnoreCase)) return prefix + si.Mapping_GyroLeanX;
                if (axis.Equals("Lean Y",     System.StringComparison.OrdinalIgnoreCase)) return prefix + si.Mapping_GyroLeanY;
                if (axis.Equals("Tilt X",     System.StringComparison.OrdinalIgnoreCase)) return prefix + si.Mapping_GyroTiltX;
                if (axis.Equals("Tilt Y",     System.StringComparison.OrdinalIgnoreCase)) return prefix + si.Mapping_GyroTiltY;
                return null;
            }

            // Flick stick descriptors (#225) → localized display names. The
            // leading 'F' never enters the I/H prefix grammar, so the prefix
            // here is always empty. Kept for shape consistency. Touch-surface
            // forms (v26) MUST resolve before the stick-name tail test: their
            // half suffix also ends with "Left".
            if (PadForge.Engine.Common.Mapping.SourceCoercion.IsFlickStickDescriptor(s))
            {
                var si = Strings.Instance;
                if (PadForge.Engine.Common.Mapping.SourceCoercion.TryGetFlickStickTouchpad(
                        s, out int fsPad, out int fsHalf))
                {
                    string label = string.Format(si.Mapping_FlickStickTouchpad_Format, fsPad + 1);
                    // 1 / 2 = SourceCoercion.TouchpadHalfLeft / Right (the
                    // MenuDefinitionEntry.HostHalf encoding).
                    if (fsHalf == 1)
                        label += " (" + si.Menu_Half_Left + ")";
                    else if (fsHalf == 2)
                        label += " (" + si.Menu_Half_Right + ")";
                    return prefix + label;
                }
                bool leftStick = s.Trim().EndsWith("Left", System.StringComparison.OrdinalIgnoreCase);
                return prefix + (leftStick ? si.Mapping_FlickStickLeft : si.Mapping_FlickStickRight);
            }

            // NFC tag descriptors (#241): "Any NFC Tag" and "NFC Tag N".
            // The numbered form resolves its registry button back to the
            // user's tag name. An unregistered/removed button falls back to
            // the generic label so a stale binding still reads sensibly.
            if (PadForge.Engine.Common.Mapping.SourceCoercion.TryGetNfcTagButton(s, out int nfcButton))
            {
                var si = Strings.Instance;
                if (nfcButton == 0) return prefix + si.Mapping_AnyNfcTag;
                foreach (var tag in PadForge.Common.Input.NfcTagRegistry.Tags)
                    if (tag.Button == nfcButton)
                        return prefix + string.Format(si.Mapping_NfcTagNamed, tag.Name);
                return prefix + string.Format(si.Mapping_NfcTagNamed, "#" + nfcButton);
            }

            // Voice phrase descriptors (#317): "Any Voice Phrase" and
            // "Voice Phrase N". Same registry round-trip as NFC: the
            // numbered form resolves back to the user's phrase name, and
            // a removed button falls back to the generic label.
            if (PadForge.Engine.Common.Mapping.SourceCoercion.TryGetVoicePhraseButton(s, out int vpButton))
            {
                var si = Strings.Instance;
                if (vpButton == 0) return prefix + si.Mapping_AnyVoicePhrase;
                foreach (var ph in PadForge.Common.Input.VoicePhraseRegistry.Phrases)
                    if (ph.Button == vpButton)
                        return prefix + string.Format(si.Mapping_VoicePhraseNamed, ph.Name);
                return prefix + string.Format(si.Mapping_VoicePhraseNamed, "#" + vpButton);
            }

            // Bundled motion-passthrough descriptors → localized display names.
            if (s.StartsWith("Motion ", System.StringComparison.Ordinal))
            {
                var si = Strings.Instance;
                string sub = s.Substring(7).Trim();
                if (sub.Equals("Gyro",  System.StringComparison.OrdinalIgnoreCase)) return prefix + si.Mapping_MotionGyro;
                if (sub.Equals("Accel", System.StringComparison.OrdinalIgnoreCase)) return prefix + si.Mapping_MotionAccel;
                if (sub.Equals("Lean",  System.StringComparison.OrdinalIgnoreCase)) return prefix + si.Mapping_MotionLean;
                if (sub.Equals("Gyro L", System.StringComparison.OrdinalIgnoreCase)) return prefix + si.Mapping_MotionGyroAux;
                // Aux lean (#199): this reverse path has no device context, so
                // the neutral label stands in for the contextual one.
                if (sub.Equals("Lean L", System.StringComparison.OrdinalIgnoreCase)) return prefix + si.Mapping_AuxMotionLean;
                if (sub.Equals("Accel L", System.StringComparison.OrdinalIgnoreCase)) return prefix + si.Mapping_AuxMotionAccel;
                return null;
            }

            // Mouse-gesture pulses (issue #200) -> localized labels.
            // Grammar: "Mouse Gesture {buttonIndex} {Gesture}".
            if (s.StartsWith("Mouse Gesture ", System.StringComparison.Ordinal))
            {
                var si = Strings.Instance;
                var mg = s.Split(new[] { ' ' }, 4, System.StringSplitOptions.RemoveEmptyEntries);
                if (mg.Length < 4 || !int.TryParse(mg[2], out int mgBtn)
                    || mgBtn < 0
                    || mgBtn >= PadForge.Engine.Mouse.MouseGestureContext.ButtonCount) return null;
                string g = mg[3].Trim();
                string word =
                      g.Equals("Left",  System.StringComparison.OrdinalIgnoreCase) ? si.Mapping_MouseGestureLeft
                    : g.Equals("Right", System.StringComparison.OrdinalIgnoreCase) ? si.Mapping_MouseGestureRight
                    : g.Equals("Up",    System.StringComparison.OrdinalIgnoreCase) ? si.Mapping_MouseGestureUp
                    : g.Equals("Down",  System.StringComparison.OrdinalIgnoreCase) ? si.Mapping_MouseGestureDown
                    : g.Equals("Click", System.StringComparison.OrdinalIgnoreCase) ? si.Mapping_MouseGestureClick
                    : null;
                if (word == null) return null;
                // X1/X2 are proper button names with no locale variants.
                // Index 5 = the Custom activation (discussion #216).
                string[] mgNames = { si.Mouse_LeftClick, si.Mouse_MiddleClick, si.Mouse_RightClick, "X1", "X2", si.Mapping_MouseGestureCustom };
                return prefix + string.Format(si.Mapping_MouseGesture_Format, mgNames[mgBtn], word);
            }

            // A mouse's travel held as a wheel (#600): the picker's own two
            // names, with no device objects to read them from.
            if (PadForge.Engine.Common.Mapping.SourceCoercion.IsMouseTravelDescriptor(s))
            {
                if (s == PadForge.Engine.Common.Mapping.SourceCoercion.MouseTravelXDescriptor) return prefix + Strings.Instance.Mapping_MouseTravelX;
                if (s == PadForge.Engine.Common.Mapping.SourceCoercion.MouseTravelYDescriptor) return prefix + Strings.Instance.Mapping_MouseTravelY;
                if (s == PadForge.Engine.Common.Mapping.SourceCoercion.WheelTravelDescriptor) return prefix + Strings.Instance.Mapping_WheelTravel;
                if (s == PadForge.Engine.Common.Mapping.SourceCoercion.WheelTravelSidewaysDescriptor) return prefix + Strings.Instance.Mapping_WheelTravelSideways;
                return null;
            }

            // Abstract "Gamepad ..." family (issue #9) → localized display.
            // Device-agnostic, so it resolves without device-object metadata.
            // padPrefixAlways marks the any-device context here too, which
            // keeps the Gamepad prefix on a stick ring.
            if (s.StartsWith("Gamepad ", System.StringComparison.Ordinal))
            {
                string gp = ResolveGamepadText(s, anyDevice: padPrefixAlways);
                return gp == null ? null : prefix + gp;
            }

            string[] parts = s.Split(' ', System.StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 2 || !int.TryParse(parts[1], out int index))
                return null;

            string typeName = parts[0].ToLowerInvariant();

            for (int i = 0; i < objects.Length; i++)
            {
                var obj = objects[i];
                if (obj.InputIndex != index)
                    continue;

                bool match = typeName switch
                {
                    "button" => obj.IsButton,
                    "axis" => obj.IsAxis && !obj.IsSlider,
                    "slider" => obj.IsSlider,
                    "pov" => obj.IsPov,
                    _ => false
                };

                if (match && !string.IsNullOrEmpty(obj.Name))
                {
                    string display = LocalizeObjectName(obj.Name);

                    if (typeName == "pov" && parts.Length >= 3)
                    {
                        string dir = ResolvePovDirection(parts[2]);
                        display = obj.Name == "D-Pad"
                            ? $"{display} {dir}"
                            : string.Format(Strings.Instance.Mapping_POV_Format, index, dir);
                    }

                    if (!string.IsNullOrEmpty(prefix))
                    {
                        string prefixLabel = ResolvePrefixLabel(prefix);
                        if (!string.IsNullOrEmpty(prefixLabel))
                            display = $"{prefixLabel} {display}";
                    }
                    return display;
                }
            }
            return null;
        }

        /// <summary>Localized display phrase for a touchpad window token
        /// (v18 grammar: SourceCoercion.ParseTouchpadHalf). Left / Right
        /// reuse the menu editor's half atoms. The vertical halves and the
        /// diamond quadrants carry their own Mapping_TouchpadWindow_*
        /// keys (added with #239, replacing the verbatim-token stopgap
        /// the v18 batch shipped). Returns null outside the grammar.</summary>
        private static string TouchpadWindowPhrase(string token) => token switch
        {
            "Left" => Strings.Instance.Menu_Half_Left,
            "Right" => Strings.Instance.Menu_Half_Right,
            "Upper" => Strings.Instance.Mapping_TouchpadWindow_Upper,
            "Lower" => Strings.Instance.Mapping_TouchpadWindow_Lower,
            "North" => Strings.Instance.Mapping_TouchpadWindow_North,
            "South" => Strings.Instance.Mapping_TouchpadWindow_South,
            "East"  => Strings.Instance.Mapping_TouchpadWindow_East,
            "West"  => Strings.Instance.Mapping_TouchpadWindow_West,
            _ => null,
        };

        /// <summary>Localized display phrase for a PRESSURE window token
        /// (#239 grammar): the v18 window vocabulary plus the pressure-only
        /// Center zone of the exclusive five-zone DS3-sim layout. Center
        /// stays OUT of <see cref="TouchpadWindowPhrase"/> because no other
        /// family accepts it (SourceCoercion.TryParseTouchpadAxis parses
        /// Center for the Pressure axis only), so Click / Down / Ring
        /// windows keep resolving null on it. Returns null outside the
        /// grammar.</summary>
        private static string TouchpadPressureZonePhrase(string token)
            => token == "Center"
                ? Strings.Instance.Mapping_TouchpadWindow_Center
                : TouchpadWindowPhrase(token);

        /// <summary>The nine window tokens the Pressure axis accepts
        /// (#239), picker-iteration order. The four halves and four
        /// diamond quadrants come from the v18 vocabulary, Center is the
        /// pressure-only fifth zone.</summary>
        private static readonly string[] TouchpadPressureZoneTokens =
            { "Left", "Right", "Upper", "Lower", "North", "South", "East", "West", "Center" };

        /// <summary>True for the four diamond-quadrant window tokens (v18),
        /// the only tokens the 7-token composed form may lead with.</summary>
        private static bool IsTouchpadQuadrantToken(string token)
            => token is "North" or "South" or "East" or "West";

        /// <summary>Friendly member label for the abstract gamepad family
        /// (the token after <c>"Gamepad "</c>). Reuses the existing DevObj_*
        /// labels so the family reads the same as the raw per-device entries,
        /// only prefixed by "Gamepad". Paddle members carry SDL's physical
        /// name (Right/Left Paddle 1/2) so the user sees which paddle a
        /// family index means. Returns null for an unrecognized member.</summary>
        private static string GamepadMemberDisplay(string member)
        {
            var si = Strings.Instance;
            switch (member)
            {
                case "ButtonA": return "A";
                case "ButtonB": return "B";
                case "ButtonX": return "X";
                case "ButtonY": return "Y";
                case "LeftShoulder":  return si.DevObj_LeftShoulder;
                case "RightShoulder": return si.DevObj_RightShoulder;
                case "ButtonBack":    return si.DevObj_Back;
                case "ButtonStart":   return si.DevObj_Start;
                case "LeftStick":     return si.DevObj_LeftStickButton;
                case "RightStick":    return si.DevObj_RightStickButton;
                case "ButtonGuide":   return si.DevObj_Guide;
                case "Paddle1": return si.DevObj_RightPaddle1;
                case "Paddle2": return si.DevObj_LeftPaddle1;
                case "Paddle3": return si.DevObj_RightPaddle2;
                case "Paddle4": return si.DevObj_LeftPaddle2;
                case "DPadUp":    return $"{si.DevObj_DPad} {ResolvePovDirection("Up")}";
                case "DPadDown":  return $"{si.DevObj_DPad} {ResolvePovDirection("Down")}";
                case "DPadLeft":  return $"{si.DevObj_DPad} {ResolvePovDirection("Left")}";
                case "DPadRight": return $"{si.DevObj_DPad} {ResolvePovDirection("Right")}";
                case "LeftStickX":   return si.DevObj_LeftStickX;
                case "LeftStickY":   return si.DevObj_LeftStickY;
                case "RightStickX":  return si.DevObj_RightStickX;
                case "RightStickY":  return si.DevObj_RightStickY;
                case "LeftTrigger":  return si.DevObj_LeftTrigger;
                case "RightTrigger": return si.DevObj_RightTrigger;
                // Stick deflection rings (translator v17): not alias-table
                // members (they read the axis PAIR, not one canonical
                // input), but they live in the same "Gamepad " namespace so
                // the reverse resolver and the pickers name them here.
                case "LeftStickRing":  return si.Mapping_LeftStickRing;
                case "RightStickRing": return si.Mapping_RightStickRing;
                // Capsense touch channels (translator v26): the fork's
                // SDL_GetGamepadCapSense family, same non-alias namespace
                // rule as the rings.
                case "LeftStickTouch":  return si.Mapping_CapSenseLeftStickTouch;
                case "RightStickTouch": return si.Mapping_CapSenseRightStickTouch;
                case "LeftGripTouch":   return si.Mapping_CapSenseLeftGripTouch;
                case "RightGripTouch":  return si.Mapping_CapSenseRightGripTouch;
                default: return null;
            }
        }

        /// <summary>The device's own descriptor for an abstract
        /// <c>"Gamepad ..."</c> name stored with a concrete device, or null
        /// for any other pair. The abstract names are offered only under
        /// "(Any device)", so a source picked as "Gamepad A" under a
        /// controller before that (descriptor "Gamepad ButtonA" with the
        /// controller's guid) has no entry of its own any more. It resolves
        /// to the controller's own entry for the same read, "Button 0" listed
        /// as A. Both spellings read the same input on that device, so a
        /// picker that writes the entry back stores an equivalent binding,
        /// still on that device.</summary>
        internal static string PinnedAliasCanonical(string descriptor, string deviceGuid)
            => string.IsNullOrEmpty(deviceGuid)
                ? null
                : PadForge.Engine.Common.Mapping.SourceCoercion.ResolveGamepadAlias(descriptor);

        /// <summary>The picker entry for a stored descriptor and device: the
        /// entry with that descriptor on that device (the empty guid matching
        /// the "(Any device)" group), else that device's own entry for an
        /// abstract name (<see cref="PinnedAliasCanonical"/>), else null.
        /// Both comparisons ignore case. An activation input stores which way
        /// it is pressed ahead of the name (InputManager.PressPick), and the
        /// entry is found by the name.</summary>
        internal static InputChoice FindChoiceOnDevice(
            System.Collections.Generic.IEnumerable<InputChoice> choices, string descriptor, string deviceGuid)
        {
            if (choices == null || string.IsNullOrEmpty(descriptor)) return null;
            string guid = deviceGuid ?? "";
            string canonical = PinnedAliasCanonical(descriptor, guid);
            InputChoice canonicalMatch = null;
            foreach (var c in choices)
            {
                if (c == null || !string.Equals(c.DeviceGuid ?? "", guid, System.StringComparison.OrdinalIgnoreCase))
                    continue;
                if (string.Equals(c.Descriptor, descriptor, System.StringComparison.OrdinalIgnoreCase))
                    return c;
                if (canonicalMatch == null && canonical != null
                    && string.Equals(c.Descriptor, canonical, System.StringComparison.OrdinalIgnoreCase))
                    canonicalMatch = c;
            }
            if (canonicalMatch != null) return canonicalMatch;
            string input = PadForge.Engine.Common.Mapping.SourceCoercion.StripLegacyPrefix(descriptor, out bool invert, out bool half);
            return invert || half ? FindChoiceOnDevice(choices, input, deviceGuid) : null;
        }

        /// <summary>The picker's device-independent "(Any device)" group
        /// (#9): every descriptor namespace that resolves per-device at
        /// evaluation time rather than naming a concrete controller. An
        /// empty-guid source ("first device on the slot", which is what the
        /// Workshop translator emits on every row) selects OUT of this group,
        /// so the picker never has to borrow a concrete device's entry for a
        /// device-agnostic pick, and a slot with no devices at all still
        /// offers a working namespace. The set mirrors what the translator
        /// can emit with an empty guid, plus the Pressure member the #9 plan
        /// includes in the abstract family:
        /// the 25 "Gamepad ..." alias members (SourceCoercion
        /// .GamepadAliasTable), the "Gyro ..." quartet, and per touchpad
        /// surface 0/1 the "Touchpad {p} ..." finger axes, Click, touch
        /// spots, anchor D-pad, and stick output. Callers tag each choice
        /// with the empty device guid so the GroupStyle header renders the
        /// "(Any device)" label. Touchpad display names always carry the
        /// 1-based pad prefix: with no device bound there is no single-pad
        /// case to shorten for.</summary>
        internal static InputChoice[] BuildDeviceAgnosticChoices()
        {
            var si = Strings.Instance;
            var list = new System.Collections.Generic.List<InputChoice>();
            foreach (var (member, _) in PadForge.Engine.Common.Mapping.SourceCoercion.GamepadAliasTable)
            {
                string memberDisplay = GamepadMemberDisplay(member);
                if (memberDisplay == null) continue;
                list.Add(new InputChoice
                {
                    Descriptor = "Gamepad " + member,
                    DisplayName = string.Format(si.Mapping_Gamepad_Format, memberDisplay)
                });
            }

            list.Add(new InputChoice { Descriptor = "Gyro Pitch",      DisplayName = si.Mapping_GyroPitch });
            list.Add(new InputChoice { Descriptor = "Gyro Yaw",        DisplayName = si.Mapping_GyroYaw });
            list.Add(new InputChoice { Descriptor = "Gyro Roll",       DisplayName = si.Mapping_GyroRoll });
            list.Add(new InputChoice { Descriptor = "Gyro Horizontal", DisplayName = si.Mapping_GyroHorizontal });

            // Gravity-lean pair (translator v26): sustained tilt from the
            // low-passed accelerometer, the gyro-hosted dpad / deflection
            // channel. Emitted with the empty guid, so the abstract
            // namespace offers it (the flick-stick rule).
            list.Add(new InputChoice { Descriptor = PadForge.Engine.Common.Mapping.SourceCoercion.GyroLeanXDescriptor, DisplayName = si.Mapping_GyroLeanX });
            list.Add(new InputChoice { Descriptor = PadForge.Engine.Common.Mapping.SourceCoercion.GyroLeanYDescriptor, DisplayName = si.Mapping_GyroLeanY });
            list.Add(new InputChoice { Descriptor = PadForge.Engine.Common.Mapping.SourceCoercion.GyroTiltXDescriptor, DisplayName = si.Mapping_GyroTiltX });
            list.Add(new InputChoice { Descriptor = PadForge.Engine.Common.Mapping.SourceCoercion.GyroTiltYDescriptor, DisplayName = si.Mapping_GyroTiltY });

            // Flick stick (#225): the translator emits these with the empty
            // guid, so the abstract namespace must offer them too.
            list.Add(new InputChoice { Descriptor = PadForge.Engine.Common.Mapping.SourceCoercion.FlickStickRightDescriptor, DisplayName = si.Mapping_FlickStickRight });
            list.Add(new InputChoice { Descriptor = PadForge.Engine.Common.Mapping.SourceCoercion.FlickStickLeftDescriptor,  DisplayName = si.Mapping_FlickStickLeft });

            // Stick deflection rings (translator v17): emitted with the
            // empty guid for stick-hosted Outer Ring bindings, so the
            // abstract namespace offers them too (the flick-stick rule).
            list.Add(new InputChoice { Descriptor = PadForge.Engine.Common.Mapping.SourceCoercion.LeftStickRingDescriptor,  DisplayName = string.Format(si.Mapping_Gamepad_Format, si.Mapping_LeftStickRing) });
            list.Add(new InputChoice { Descriptor = PadForge.Engine.Common.Mapping.SourceCoercion.RightStickRingDescriptor, DisplayName = string.Format(si.Mapping_Gamepad_Format, si.Mapping_RightStickRing) });

            // Capsense touch channels (translator v26): the fork's
            // SDL_GetGamepadCapSense family (stick tops, grip handles),
            // same non-alias "Gamepad " namespace rule as the rings.
            foreach (var (capDesc, _) in PadForge.Engine.Common.Mapping.SourceCoercion.CapSenseTable)
            {
                string capLabel = ResolveGamepadText(capDesc);
                if (capLabel != null)
                    list.Add(new InputChoice { Descriptor = capDesc, DisplayName = capLabel });
            }

            // Two touchpad surfaces: the translator's trackpad resolvers
            // emit pad indices 0 (LEFT) and 1 (RIGHT, Steam Controller /
            // Deck era configs). Descriptor spellings match the resolver
            // output exactly. Display strings reuse the per-device picker's
            // keys so the two lists read the same.
            for (int p = 0; p < 2; p++)
            {
                string PadWrap(string label) =>
                    string.Format(si.Mapping_TouchpadGesture_PadPrefix_Format, p + 1, label);

                list.Add(new InputChoice { Descriptor = $"Touchpad {p} Finger 0 X",        DisplayName = string.Format(si.Mapping_TouchpadFingerX_Format,        p + 1, 1) });
                list.Add(new InputChoice { Descriptor = $"Touchpad {p} Finger 0 Y",        DisplayName = string.Format(si.Mapping_TouchpadFingerY_Format,        p + 1, 1) });
                list.Add(new InputChoice { Descriptor = $"Touchpad {p} Finger 0 Down",     DisplayName = string.Format(si.Mapping_TouchpadFingerTouch_Format,    p + 1, 1) });
                list.Add(new InputChoice { Descriptor = $"Touchpad {p} Finger 0 Pressure", DisplayName = string.Format(si.Mapping_TouchpadFingerPressure_Format, p + 1, 1) });
                // Windowed Pressure (#239): the nine zone reads, offered on
                // EVERY pad (unlike the v18 halves below) because the
                // five-zone DS3-sim lives per physical pad: a Steam
                // Controller simulates the full DualShock 3 with left-pad
                // zones as the D-pad and right-pad zones as the face
                // buttons. Display names match ResolveDescriptorText
                // exactly (the mirror-closure test).
                foreach (var w in TouchpadPressureZoneTokens)
                    list.Add(new InputChoice
                    {
                        Descriptor = $"Touchpad {p} Finger 0 Pressure {w}",
                        DisplayName = string.Format(si.Mapping_TouchpadFingerPressure_Format, p + 1, 1)
                            + " (" + TouchpadPressureZonePhrase(w) + ")",
                    });
                // Finger ring (v26): the edge-ring pair read the translator
                // emits for Steam's edge_binding_radius / _invert geometry.
                // Display name matches ResolveDescriptorText exactly (the
                // mirror-closure test).
                list.Add(new InputChoice { Descriptor = $"Touchpad {p} Finger 0 Ring",     DisplayName = string.Format(si.Mapping_TouchpadFingerRing_Format,     p + 1, 1) });
                // Touch-surface flick stick (v26), the flick-stick rule.
                list.Add(new InputChoice
                {
                    Descriptor = PadForge.Engine.Common.Mapping.SourceCoercion.FlickStickTouchpadPrefix + p,
                    DisplayName = string.Format(si.Mapping_FlickStickTouchpad_Format, p + 1),
                });
                // Region-windowed halves (#9 B-1) live on pad 0 only: the
                // halves model Steam's split of a SINGLE physical pad
                // (DS4 / DualSense), which is always pad 0. Multi-pad
                // devices have a real pad per half and don't need them.
                if (p == 0)
                {
                    list.Add(new InputChoice { Descriptor = $"Touchpad {p} Finger 0 X Left",     DisplayName = string.Format(si.Mapping_TouchpadFingerXLeft_Format,      p + 1, 1) });
                    list.Add(new InputChoice { Descriptor = $"Touchpad {p} Finger 0 X Right",    DisplayName = string.Format(si.Mapping_TouchpadFingerXRight_Format,     p + 1, 1) });
                    list.Add(new InputChoice { Descriptor = $"Touchpad {p} Finger 0 Y Left",     DisplayName = string.Format(si.Mapping_TouchpadFingerYLeft_Format,      p + 1, 1) });
                    list.Add(new InputChoice { Descriptor = $"Touchpad {p} Finger 0 Y Right",    DisplayName = string.Format(si.Mapping_TouchpadFingerYRight_Format,     p + 1, 1) });
                    list.Add(new InputChoice { Descriptor = $"Touchpad {p} Finger 0 Down Left",  DisplayName = string.Format(si.Mapping_TouchpadFingerTouchLeft_Format,  p + 1, 1) });
                    list.Add(new InputChoice { Descriptor = $"Touchpad {p} Finger 0 Down Right", DisplayName = string.Format(si.Mapping_TouchpadFingerTouchRight_Format, p + 1, 1) });
                    // v18 windows (audit 2026-07-17 G2): vertical halves and
                    // the diamond quadrants join the pad-0 window family so
                    // the forms the engine reads (and the translator emits)
                    // are pickable, not import-only. Display names match
                    // ResolveDescriptorText exactly (the mirror-closure test).
                    foreach (var w in new[] { "Upper", "Lower", "North", "South", "East", "West" })
                        list.Add(new InputChoice
                        {
                            Descriptor = $"Touchpad {p} Finger 0 Down {w}",
                            DisplayName = string.Format(si.Mapping_TouchpadFingerTouch_Format, p + 1, 1)
                                + " (" + TouchpadWindowPhrase(w) + ")",
                        });
                    // Windowed clicks (v18): click composed with the finger-0
                    // window, Steam's requires_click on a half / zone.
                    foreach (var w in new[] { "Left", "Right", "Upper", "Lower" })
                        list.Add(new InputChoice
                        {
                            Descriptor = $"Touchpad {p} Click {w}",
                            DisplayName = string.Format(si.Mapping_TouchpadGesture_PadPrefix_Format, p + 1,
                                si.Mapping_TouchpadClick + " (" + TouchpadWindowPhrase(w) + ")"),
                        });
                    // Half-windowed finger ring + touch-surface flick (v26):
                    // the single-pad left_/right_trackpad split, pad-0 rule.
                    foreach (var w in new[] { "Left", "Right" })
                    {
                        list.Add(new InputChoice
                        {
                            Descriptor = $"Touchpad {p} Finger 0 Ring {w}",
                            DisplayName = string.Format(si.Mapping_TouchpadFingerRing_Format, p + 1, 1)
                                + " (" + TouchpadWindowPhrase(w) + ")",
                        });
                        list.Add(new InputChoice
                        {
                            Descriptor = PadForge.Engine.Common.Mapping.SourceCoercion.FlickStickTouchpadPrefix + p + " " + w,
                            DisplayName = string.Format(si.Mapping_FlickStickTouchpad_Format, p + 1)
                                + " (" + TouchpadWindowPhrase(w) + ")",
                        });
                    }
                }
                // Absolute pointer (#9 B-15): the translator emits these
                // with the empty guid for trackpad mouse_region groups, so
                // the abstract namespace must offer them (the flick-stick
                // precedent). Halves follow the Finger family's pad-0 rule.
                list.Add(new InputChoice { Descriptor = $"Touchpad {p} Pointer X", DisplayName = string.Format(si.Mapping_TouchpadPointerX_Format, p + 1) });
                list.Add(new InputChoice { Descriptor = $"Touchpad {p} Pointer Y", DisplayName = string.Format(si.Mapping_TouchpadPointerY_Format, p + 1) });
                if (p == 0)
                {
                    list.Add(new InputChoice { Descriptor = $"Touchpad {p} Pointer X Left",  DisplayName = string.Format(si.Mapping_TouchpadPointerXLeft_Format,  p + 1) });
                    list.Add(new InputChoice { Descriptor = $"Touchpad {p} Pointer X Right", DisplayName = string.Format(si.Mapping_TouchpadPointerXRight_Format, p + 1) });
                    list.Add(new InputChoice { Descriptor = $"Touchpad {p} Pointer Y Left",  DisplayName = string.Format(si.Mapping_TouchpadPointerYLeft_Format,  p + 1) });
                    list.Add(new InputChoice { Descriptor = $"Touchpad {p} Pointer Y Right", DisplayName = string.Format(si.Mapping_TouchpadPointerYRight_Format, p + 1) });
                }
                list.Add(new InputChoice { Descriptor = $"Touchpad {p} Click",             DisplayName = PadWrap(si.Mapping_TouchpadClick) });
                list.Add(new InputChoice { Descriptor = $"Touchpad {p} TouchLeft",         DisplayName = PadWrap(si.Mapping_TouchpadGesture_TouchLeft) });
                list.Add(new InputChoice { Descriptor = $"Touchpad {p} TouchRight",        DisplayName = PadWrap(si.Mapping_TouchpadGesture_TouchRight) });
                list.Add(new InputChoice { Descriptor = $"Touchpad {p} DPadUp",            DisplayName = PadWrap(si.Mapping_TouchpadGesture_DPadUp) });
                list.Add(new InputChoice { Descriptor = $"Touchpad {p} DPadRight",         DisplayName = PadWrap(si.Mapping_TouchpadGesture_DPadRight) });
                list.Add(new InputChoice { Descriptor = $"Touchpad {p} DPadDown",          DisplayName = PadWrap(si.Mapping_TouchpadGesture_DPadDown) });
                list.Add(new InputChoice { Descriptor = $"Touchpad {p} DPadLeft",          DisplayName = PadWrap(si.Mapping_TouchpadGesture_DPadLeft) });
                list.Add(new InputChoice { Descriptor = $"Touchpad {p} StickX",            DisplayName = PadWrap(si.Mapping_TouchpadGesture_StickX) });
                list.Add(new InputChoice { Descriptor = $"Touchpad {p} StickY",            DisplayName = PadWrap(si.Mapping_TouchpadGesture_StickY) });
            }

            return list.ToArray();
        }

        /// <summary>Takes the legacy Invert/Half prefix ("IH", "I" or "H")
        /// off a row descriptor and returns it, empty when there is
        /// none.</summary>
        private static string SplitLegacyPrefix(ref string descriptor)
        {
            string s = descriptor ?? "";
            descriptor = PadForge.Engine.Common.Mapping.SourceCoercion.StripLegacyPrefix(s, out _, out _);
            return s.Substring(0, s.Length - descriptor.Length);
        }

        /// <summary>The device's own name for the read an abstract
        /// "Gamepad ..." name stands for ("Gamepad ButtonA" is the
        /// controller's "A"): the name of the entry its picker group selects
        /// for that name (<see cref="FindChoiceOnDevice"/>), taken from the
        /// same list builder so the two never disagree. Null for a stick
        /// ring, a flick stick or any other name with no single canonical
        /// read, and for a device that lists no such entry.</summary>
        private static string ResolvePinnedAliasText(string descriptor, UserDevice ud)
        {
            string canonical = PadForge.Engine.Common.Mapping.SourceCoercion.ResolveGamepadAlias(descriptor);
            if (canonical == null || ud == null) return null;
            foreach (var choice in BuildInputChoices(ud))
                if (string.Equals(choice.Descriptor, canonical, System.StringComparison.OrdinalIgnoreCase))
                    return choice.DisplayName;
            return null;
        }

        /// <summary>A zone, a stick sector or a two-stage pull, named by the
        /// input it reads and the numbers it reads it with.</summary>
        private static string BoundedReadText(PadForge.Engine.Common.Mapping.BoundedRead read, DeviceObjectItem[] objects, bool padPrefixAlways)
        {
            var si = Strings.Instance;
            string inner = PadForge.Engine.Common.Mapping.SourceCoercion.TryParseGyroTiltPair(read.Inner, out _, out _)
                ? si.Pad_GyroTilt_Header
                : ResolveDescriptorText(read.Inner, objects, padPrefixAlways) ?? read.Inner;
            switch (read.Kind)
            {
                case PadForge.Engine.Common.Mapping.BoundedReadKind.Wedge:
                    return string.Format(si.Mapping_Sector_Format, inner, ResolvePovDirection(NearestDirection(read.Center)));
                case PadForge.Engine.Common.Mapping.BoundedReadKind.Disc:
                    double bearing = System.Math.Atan2(-read.CenterY, read.CenterX) * 180.0 / System.Math.PI;
                    return string.Format(si.Mapping_Sector_Format, inner,
                        ResolvePovDirection(NearestDirection(bearing < 0 ? bearing + 360.0 : bearing)));
                case PadForge.Engine.Common.Mapping.BoundedReadKind.Ring:
                    return inner;
                case PadForge.Engine.Common.Mapping.BoundedReadKind.Hold:
                    return string.Format(si.Mapping_Sector_Format, inner, ResolvePovDirection(ComponentWay(read)));
                case PadForge.Engine.Common.Mapping.BoundedReadKind.Level:
                case PadForge.Engine.Common.Mapping.BoundedReadKind.Pull:
                case PadForge.Engine.Common.Mapping.BoundedReadKind.Press:
                    // A pair's length is its edge, a component the way it
                    // points, and a trigger its pull and style.
                    if (read.ComponentAxis == 2) return inner;
                    if (read.ComponentAxis >= 0)
                        return string.Format(si.Mapping_Sector_Format, inner, ResolvePovDirection(ComponentWay(read)));
                    if (read.Kind == PadForge.Engine.Common.Mapping.BoundedReadKind.Level)
                        return string.Format(si.Mapping_Sector_Format, inner,
                            read.PressRadius < 50 ? si.Mapping_Stage_Soft : si.Mapping_Stage_Full);
                    string pull = read.IsFull ? si.Mapping_Stage_Full : si.Mapping_Stage_Soft;
                    return read.Style switch
                    {
                        0 => string.Format(si.Mapping_Sector_Format, inner, pull),
                        1 => string.Format(si.Mapping_StageNoWait_Format, inner, si.Mapping_Stage_HairTrigger, pull),
                        _ => string.Format(si.Mapping_Stage_Format, inner,
                            read.Style == 5 ? si.Mapping_Stage_HipFireExclusive : si.Mapping_Stage_HipFire, pull,
                            PadForge.Engine.Common.Mapping.BoundedReads.HipFireWindowMs(read.Style)),
                    };
                case PadForge.Engine.Common.Mapping.BoundedReadKind.Between:
                    string half = read.HalfAxis ? HalfDirection(read.Inner, read.Invert) : null;
                    if (half != null) inner = string.Format(si.Mapping_Sector_Format, inner, ResolvePovDirection(half));
                    return string.Format(si.Mapping_Between_Format, inner, read.Low, read.High);
                case PadForge.Engine.Common.Mapping.BoundedReadKind.Sector:
                    // A full turn is a zone of the ring alone, with no direction.
                    if (read.HalfWidth >= 180)
                        return read.OuterX > 0 ? string.Format(si.Mapping_Between_Format, inner, read.DeadZone, read.OuterX) : inner;
                    return string.Format(si.Mapping_Sector_Format, inner, ResolvePovDirection(NearestDirection(read.Center)));
                default:
                    string mode = read.Mode switch
                    {
                        PadForge.Engine.Common.Mapping.TwoStageMode.HairTrigger => si.Mapping_Stage_HairTrigger,
                        PadForge.Engine.Common.Mapping.TwoStageMode.HipFire => si.Mapping_Stage_HipFire,
                        _ => si.Mapping_Stage_HipFireExclusive,
                    };
                    string stage = read.IsFull ? si.Mapping_Stage_Full : si.Mapping_Stage_Soft;
                    return read.Mode == PadForge.Engine.Common.Mapping.TwoStageMode.HairTrigger
                        ? string.Format(si.Mapping_StageNoWait_Format, inner, mode, stage)
                        : string.Format(si.Mapping_Stage_Format, inner, mode, stage, read.WaitMs);
            }
        }

        /// <summary>The way a component read points: X is right and left, Y
        /// down and up (the pair's frame, +Y down).</summary>
        private static string ComponentWay(PadForge.Engine.Common.Mapping.BoundedRead read)
            => read.ComponentAxis == 0
                ? (read.ComponentSign < 0 ? "Left" : "Right")
                : (read.ComponentSign < 0 ? "Up" : "Down");

        /// <summary>The way a half-axis read of a stick or the gyro points, in
        /// the import tables' convention (Invert is up on a stick's Y, and down
        /// on the gyro's pitch), or null for an input with no named way.</summary>
        private static string HalfDirection(string inner, bool invert)
        {
            if (inner.EndsWith("StickX", System.StringComparison.Ordinal)) return invert ? "Left" : "Right";
            if (inner.EndsWith("StickY", System.StringComparison.Ordinal)) return invert ? "Up" : "Down";
            if (inner == "Gyro Pitch") return invert ? "Down" : "Up";
            if (inner == "Gyro Yaw") return invert ? "Right" : "Left";
            return null;
        }

        /// <summary>The nearest of the eight directions to a sector's center,
        /// in degrees counterclockwise from right (BoundedRead.Center's
        /// bearing, so 90 is up).</summary>
        private static string NearestDirection(double degrees)
        {
            string[] ways = { "Right", "UpRight", "Up", "UpLeft", "Left", "DownLeft", "Down", "DownRight" };
            double d = ((degrees % 360.0) + 360.0) % 360.0;
            return ways[(int)System.Math.Round(d / 45.0) % 8];
        }

        /// <summary>Reverse-resolves a <c>"Gamepad ..."</c> descriptor to its
        /// localized display (<c>"Gamepad Left Stick X"</c>). Returns null when
        /// the descriptor is not a recognized gamepad-family member. Shared by
        /// the row resolver, the neg/extra resolver, and the picker builder so
        /// all three stay in lockstep with SourceCoercion.GamepadAliasTable.
        /// <paramref name="anyDevice"/> false is a concrete controller's
        /// context, where a stick ring is that controller's own input and is
        /// named like its sticks, without the Gamepad prefix ("Left Stick
        /// Ring"). The prefix marks the device-agnostic family of the
        /// "(Any device)" group.</summary>
        internal static string ResolveGamepadText(string descriptor, bool anyDevice = true)
        {
            if (string.IsNullOrEmpty(descriptor)
                || !descriptor.StartsWith("Gamepad ", System.StringComparison.Ordinal))
                return null;
            string member = descriptor.Substring("Gamepad ".Length).Trim();
            string memberDisplay = GamepadMemberDisplay(member);
            if (memberDisplay == null) return null;
            if (!anyDevice
                && (PadForge.Engine.Common.Mapping.SourceCoercion.IsStickRingDescriptor(descriptor)
                    || PadForge.Engine.Common.Mapping.SourceCoercion.IsCapSenseDescriptor(descriptor)))
                return memberDisplay;
            return string.Format(Strings.Instance.Mapping_Gamepad_Format, memberDisplay);
        }

        /// <summary>
        /// Maps an Engine-level object name (invariant English) to its localized display string.
        /// Falls back to the original name if no localization is defined.
        /// </summary>
        internal static string LocalizeObjectName(string name)
        {
            var s = Strings.Instance;
            // Dynamic consumer usages outside the fixed ConsumerUsageTable
            // arrive as "Consumer 0xNNNN" (issue #168). Localize the leading
            // word so the fallback chip/picker label isn't half-English.
            if (name != null && name.StartsWith("Consumer 0x", System.StringComparison.Ordinal))
                return string.Format(s.DevObj_ConsumerDynamic_Format, name.Substring("Consumer ".Length));
            var localized = name switch
            {
                "Pen Barrel" => s.Tablet_Barrel,
                "Pen Secondary Barrel" => s.Tablet_SecondaryBarrel,
                "Pen Eraser" => s.Tablet_Eraser,
                "Pen Inverted" => s.Tablet_Inverted,
                "Pen In Range" => s.Tablet_InRange,
                "Any NFC Tag" => s.Mapping_NfcAnyTag,
                // The rows that publish English names and are translated
                // here: a microphone's Any Phrase (#317), the Twitch Chat
                // row's Any Command (#555), a Falcon's handle axes (#521) and
                // a keyboard screen's keys (#519, the numbered soft keys
                // below the switch).
                PadForge.Common.Input.MicrophoneInputDevice.AnyPhraseName => s.Voice_AnyPhrase,
                PadForge.Common.Input.Twitch.TwitchChatDevice.AnyCommandName => s.TwitchChat_AnyCommand,
                PadForge.Common.Input.Falcon.FalconDevice.AxisNameLeftRight => s.Falcon_Axis_LeftRight,
                PadForge.Common.Input.Falcon.FalconDevice.AxisNameUpDown => s.Falcon_Axis_UpDown,
                PadForge.Common.Input.Falcon.FalconDevice.AxisNameInOut => s.Falcon_Axis_InOut,
                PadForge.Common.Input.KeyboardScreenDevice.AppletKeyName => s.KeyboardScreenKey_Applet,
                "Screen Left" => s.KeyboardScreenKey_G19Left,
                "Screen Right" => s.KeyboardScreenKey_G19Right,
                "Screen OK" => s.KeyboardScreenKey_G19Ok,
                "Screen Cancel" => s.KeyboardScreenKey_G19Cancel,
                "Screen Up" => s.KeyboardScreenKey_G19Up,
                "Screen Down" => s.KeyboardScreenKey_G19Down,
                "Screen Menu" => s.KeyboardScreenKey_G19Menu,
                "Screen Settings" => s.KeyboardScreenKey_G19Settings,
                "Left Stick X" => s.DevObj_LeftStickX,
                "Left Stick Y" => s.DevObj_LeftStickY,
                "Left Trigger" => s.DevObj_LeftTrigger,
                "Right Stick X" => s.DevObj_RightStickX,
                "Right Stick Y" => s.DevObj_RightStickY,
                "Right Trigger" => s.DevObj_RightTrigger,
                "D-Pad" => s.DevObj_DPad,
                "Left Shoulder" => s.DevObj_LeftShoulder,
                "Right Shoulder" => s.DevObj_RightShoulder,
                "Left Stick Button" => s.DevObj_LeftStickButton,
                "Right Stick Button" => s.DevObj_RightStickButton,
                "Back" => s.DevObj_Back,
                "Start" => s.DevObj_Start,
                "Guide" => s.DevObj_Guide,
                "X Axis" => s.DevObj_XAxis,
                "Y Axis" => s.DevObj_YAxis,
                "Z Axis" => s.DevObj_ZAxis,
                "X Rotation" => s.DevObj_XRotation,
                "Y Rotation" => s.DevObj_YRotation,
                "Z Rotation" => s.DevObj_ZRotation,
                "Head Yaw" => s.HeadTracker_Yaw,
                "Head Pitch" => s.HeadTracker_Pitch,
                "Head Roll" => s.HeadTracker_Roll,
                "Head X" => s.HeadTracker_X,
                "Head Y" => s.HeadTracker_Y,
                "Head Z" => s.HeadTracker_Z,
                "Controller Yaw" => s.VrCtl_Yaw,
                "Controller Pitch" => s.VrCtl_Pitch,
                "Controller Roll" => s.VrCtl_Roll,
                "Controller X" => s.VrCtl_X,
                "Controller Y" => s.VrCtl_Y,
                "Controller Z" => s.VrCtl_Z,
                "Thumbstick X" => s.VrCtl_StickX,
                "Thumbstick Y" => s.VrCtl_StickY,
                "Grip" => s.VrCtl_Grip,
                "Thumbstick Click" => s.VrCtl_StickClick,
                "Primary Button" => s.VrCtl_Primary,
                "Secondary Button" => s.VrCtl_Secondary,
                "Menu Button" => s.VrCtl_Menu,
                "POV" => s.DevObj_POV,
                "Misc 1" => s.DevObj_Misc1,
                "Right Paddle 1" => s.DevObj_RightPaddle1,
                "Right Paddle 2" => s.DevObj_RightPaddle2,
                "Left Paddle 1" => s.DevObj_LeftPaddle1,
                "Left Paddle 2" => s.DevObj_LeftPaddle2,
                "Misc 2" => s.DevObj_Misc2,
                "Misc 3" => s.DevObj_Misc3,
                "Misc 4" => s.DevObj_Misc4,
                "Misc 5" => s.DevObj_Misc5,
                "Misc 6" => s.DevObj_Misc6,
                // Mouse axes (issue #107 rename: Speed = relative delta, Position
                // = absolute cursor). The position descriptors are localized at the
                // picker, not here, since they are not device objects.
                "Mouse Speed X" => s.Mapping_MouseSpeedX,
                "Mouse Speed Y" => s.Mapping_MouseSpeedY,
                "Mouse Scroll" => s.Mapping_MouseScroll,
                // Consumer Control buttons (issue #168), invariant names from
                // ConsumerUsageTable. Volume/track names deliberately shadow
                // the same-named keyboard VK objects: same physical button,
                // same translation (the documented double-visibility case).
                "Power" => s.DevObj_ConsumerPower,
                "Menu" => s.DevObj_ConsumerMenu,
                "OK" => s.DevObj_ConsumerOk,
                "Menu Up" => s.DevObj_ConsumerMenuUp,
                "Menu Down" => s.DevObj_ConsumerMenuDown,
                "Menu Left" => s.DevObj_ConsumerMenuLeft,
                "Menu Right" => s.DevObj_ConsumerMenuRight,
                "Menu Escape" => s.DevObj_ConsumerMenuEscape,
                "Media Play" => s.DevObj_ConsumerPlay,
                "Media Pause" => s.DevObj_ConsumerPause,
                "Record" => s.DevObj_ConsumerRecord,
                "Fast Forward" => s.DevObj_ConsumerFastForward,
                "Rewind" => s.DevObj_ConsumerRewind,
                "Next Track" => s.DevObj_ConsumerNextTrack,
                "Previous Track" => s.DevObj_ConsumerPreviousTrack,
                "Media Stop" => s.DevObj_ConsumerMediaStop,
                "Eject" => s.DevObj_ConsumerEject,
                "Play/Pause" => s.DevObj_ConsumerPlayPause,
                "Voice Command" => s.DevObj_ConsumerVoiceCommand,
                "Mute" => s.DevObj_ConsumerMute,
                "Volume Up" => s.DevObj_ConsumerVolumeUp,
                "Volume Down" => s.DevObj_ConsumerVolumeDown,
                "Quit" => s.DevObj_ConsumerQuit,
                "Channel Up" => s.DevObj_ConsumerChannelUp,
                "Channel Down" => s.DevObj_ConsumerChannelDown,
                "Media Player" => s.DevObj_ConsumerMediaPlayer,
                "Email" => s.DevObj_ConsumerEmail,
                "Calculator" => s.DevObj_ConsumerCalculator,
                "File Browser" => s.DevObj_ConsumerFileBrowser,
                "Browser Search" => s.DevObj_ConsumerBrowserSearch,
                "Browser Home" => s.DevObj_ConsumerBrowserHome,
                "Browser Back" => s.DevObj_ConsumerBrowserBack,
                "Browser Forward" => s.DevObj_ConsumerBrowserForward,
                "Browser Stop" => s.DevObj_ConsumerBrowserStop,
                "Browser Refresh" => s.DevObj_ConsumerBrowserRefresh,
                "Browser Bookmarks" => s.DevObj_ConsumerBrowserBookmarks,
                // The controllers in Bliss-Box ports (#469). Letter and numeral
                // legends (A, II, L1) pass through as printed.
                "Select" => s.DevObj_Select,
                "Mode" => s.DevObj_Mode,
                "Option" => s.DevObj_Option,
                "Run" => s.DevObj_Run,
                "Reset" => s.DevObj_Reset,
                "Home Button" => s.DevObj_HomeButton,
                "Fire" => s.DevObj_Fire,
                "Left Fire" => s.DevObj_LeftFire,
                "Right Fire" => s.DevObj_RightFire,
                "Z Trigger" => s.DevObj_ZTrigger,
                "Stick X" => s.DevObj_StickX,
                "Stick Y" => s.DevObj_StickY,
                "C-Stick X" => s.DevObj_CStickX,
                "C-Stick Y" => s.DevObj_CStickY,
                "Dial" => s.DevObj_Dial,
                "Cross" => s.Btn_Cross,
                "Circle" => s.Btn_Circle,
                "Square" => s.Btn_Square,
                "Triangle" => s.Btn_Triangle,
                _ => null
            };
            if (localized != null) return localized;

            string blissBox = LocalizeBlissBoxName(name);
            if (blissBox != null) return blissBox;

            // Keyboard key names (invariant Engine names → localized display).
            var keyLocalized = name switch
            {
                "Backspace" => s.Key_Backspace,
                "Tab" => s.Key_Tab,
                "Enter" => s.Key_Enter,
                "Shift" => s.Key_Shift,
                "Ctrl" => s.Key_Control,
                "Alt" => s.Key_Alt,
                "Pause" => s.Key_Pause,
                "CapsLock" => s.Key_CapsLock,
                "Escape" => s.Key_Escape,
                "Space" => s.Key_Space,
                "PageUp" => s.Key_PageUp,
                "PageDown" => s.Key_PageDown,
                "End" => s.Key_End,
                "Home" => s.Key_Home,
                "Left" => s.Key_Left,
                "Up" => s.Key_Up,
                "Right" => s.Key_Right,
                "Down" => s.Key_Down,
                "PrintScreen" => s.Key_PrintScreen,
                "Insert" => s.Key_Insert,
                "Delete" => s.Key_Delete,
                "LWin" => s.Key_LWin,
                "RWin" => s.Key_RWin,
                "Apps" => s.Key_Apps,
                "Numpad *" => s.Key_NumpadMultiply,
                "Numpad +" => s.Key_NumpadAdd,
                "Numpad -" => s.Key_NumpadSubtract,
                "Numpad ." => s.Key_NumpadDecimal,
                "Numpad /" => s.Key_NumpadDivide,
                "Numpad Enter" => string.Format(s.Key_Numpad, s.Key_Enter),
                "NumLock" => s.Key_NumLock,
                "ScrollLock" => s.Key_ScrollLock,
                "LShift" => s.Key_LeftShift,
                "RShift" => s.Key_RightShift,
                "LCtrl" => s.Key_LeftCtrl,
                "RCtrl" => s.Key_RightCtrl,
                "LAlt" => s.Key_LeftAlt,
                "RAlt" => s.Key_RightAlt,
                "Semicolon" => s.Key_Semicolon,
                "Equals" => s.Key_Equals,
                "Comma" => s.Key_Comma,
                "Minus" => s.Key_Minus,
                "Period" => s.Key_Period,
                "Slash" => s.Key_Slash,
                "Grave" => s.Key_Grave,
                "LeftBracket" => s.Key_LeftBracket,
                "Backslash" => s.Key_Backslash,
                "RightBracket" => s.Key_RightBracket,
                "Apostrophe" => s.Key_Apostrophe,
                _ => null
            };
            if (keyLocalized != null) return keyLocalized;

            // A monochrome keyboard screen's soft keys: "Screen Key 1"
            // through "Screen Key 4" (#519).
            if (name.StartsWith(PadForge.Common.Input.KeyboardScreenDevice.MonoKeyPrefix, System.StringComparison.Ordinal) &&
                int.TryParse(name.AsSpan(PadForge.Common.Input.KeyboardScreenDevice.MonoKeyPrefix.Length), out int screenKey))
                return string.Format(s.KeyboardScreenKey_Mono_Format, screenKey);

            // Numpad digits: "Numpad 0" through "Numpad 9"
            if (name.StartsWith("Numpad ", System.StringComparison.Ordinal) &&
                int.TryParse(name.AsSpan(7), out int numpadIdx))
                return string.Format(s.Key_Numpad, numpadIdx);

            // Keyboard keys the engine's invariant table leaves as hex
            // ("Key 0xNN"): resolve through the macro editor's VirtualKey
            // vocabulary, which names and localizes the whole VK space.
            // The one seam covers both twin surfaces (the picker and the
            // row chips localize through this method). Undefined VK values
            // keep the hex fallback.
            if (name.StartsWith("Key 0x", System.StringComparison.Ordinal)
                && int.TryParse(name.AsSpan(6), System.Globalization.NumberStyles.HexNumber,
                    System.Globalization.CultureInfo.InvariantCulture, out int vkCode)
                && System.Enum.IsDefined(typeof(PadForge.Common.VirtualKey), vkCode))
                return ViewModels.MacroAction.VirtualKeyDisplayName(
                    (PadForge.Common.VirtualKey)vkCode);

            // Parametric patterns: "Axis 6", "Slider 0", "POV 2", "Button 5".
            // "Axis N" is the generic extra-axis family (issue #193): the named
            // standard axes ("X Axis", "Left Stick X", ...) are matched by the
            // switch above and never reach this prefix test.
            if (name.StartsWith("Axis ", System.StringComparison.Ordinal) &&
                int.TryParse(name.AsSpan(5), out int axisIdx))
                return string.Format(s.DevObj_AxisN, axisIdx);

            if (name.StartsWith("Slider ", System.StringComparison.Ordinal) &&
                int.TryParse(name.AsSpan(7), out int sliderIdx))
                return string.Format(s.DevObj_Slider, sliderIdx);

            if (name.StartsWith("POV ", System.StringComparison.Ordinal) &&
                int.TryParse(name.AsSpan(4), out int hatIdx))
                return string.Format(s.DevObj_POVN, hatIdx);

            if (name.StartsWith("Button ", System.StringComparison.Ordinal) &&
                int.TryParse(name.AsSpan(7), out int btnIdx))
                return string.Format(s.DevObj_Button, btnIdx);

            return name;
        }

        /// <summary>The composed names of the controllers in Bliss-Box ports
        /// (#469): a direction after a D-pad, an arrow or a C button, a key
        /// on a keypad, a numbered fire button or dial, and a pressure, which
        /// names the button it belongs to. Null for any other name.</summary>
        private static string LocalizeBlissBoxName(string name)
        {
            if (name == null) return null;
            var s = Strings.Instance;
            var culture = System.Globalization.CultureInfo.CurrentCulture;
            const string pressure = " Pressure";
            if (name.EndsWith(pressure, System.StringComparison.Ordinal) && name.Length > pressure.Length)
                return string.Format(culture, s.DevObj_Pressure_Format,
                    LocalizeObjectName(name.Substring(0, name.Length - pressure.Length)));
            if (name.StartsWith("Right D-Pad ", System.StringComparison.Ordinal) && IsDirection(name.Substring(12)))
                return $"{s.DevObj_RightDPad} {ResolvePovDirection(name.Substring(12))}";
            if (name.StartsWith("D-Pad ", System.StringComparison.Ordinal) && IsDirection(name.Substring(6)))
                return $"{s.DevObj_DPad} {ResolvePovDirection(name.Substring(6))}";
            if (name.EndsWith(" Arrow", System.StringComparison.Ordinal) && IsDirection(name.Substring(0, name.Length - 6)))
                return string.Format(culture, s.DevObj_Arrow_Format, ResolvePovDirection(name.Substring(0, name.Length - 6)));
            if (name.StartsWith("C-", System.StringComparison.Ordinal) && IsDirection(name.Substring(2)))
                return string.Format(culture, s.DevObj_CButton_Format, ResolvePovDirection(name.Substring(2)));
            if (name.StartsWith("Keypad ", System.StringComparison.Ordinal) && name.Length == 8)
                return string.Format(culture, s.DevObj_Keypad_Format, name.Substring(7));
            if (name.StartsWith("Fire ", System.StringComparison.Ordinal) && int.TryParse(name.AsSpan(5), out int fire))
                return string.Format(culture, s.DevObj_Fire_Format, fire);
            if (name.StartsWith("Dial ", System.StringComparison.Ordinal) && int.TryParse(name.AsSpan(5), out int dial))
                return string.Format(culture, s.DevObj_Dial_Format, dial);
            return null;
        }

        private static bool IsDirection(string dir) => dir is "Up" or "Down" or "Left" or "Right";

        internal static string ResolvePrefixLabel(string prefix) => prefix.ToUpperInvariant() switch
        {
            "I" => Strings.Instance.Mapping_Inv,
            "H" => Strings.Instance.Mapping_Half,
            "IH" => Strings.Instance.Mapping_InvHalf,
            _ => ""
        };

        /// <summary>Contextual display label for the "Motion Lean L" aux-accel
        /// descriptor (#199). The sensor is the Nunchuk on Wii remotes
        /// (RVL-CNT-01 0x0306 / -TR 0x0330) and the left Joy-Con on combined
        /// Nintendo pairs. Anything else (or no device context) gets the
        /// neutral label.</summary>
        internal static string ResolveMotionLeanAuxName(PadForge.Engine.Data.UserDevice ud)
        {
            var si = Strings.Instance;
            if (ud != null && ud.VendorId == 0x057E)
            {
                if (ud.ProdId == 0x0306 || ud.ProdId == 0x0330) return si.Mapping_NunchukLean;
                return si.Mapping_LeftJoyConLean;
            }
            return si.Mapping_AuxMotionLean;
        }

        /// <summary>Contextual display label for the "Motion Shake L" aux
        /// shake descriptor (#364). Same device resolution as
        /// <see cref="ResolveMotionLeanAuxName"/>.</summary>
        internal static string ResolveMotionShakeAuxName(PadForge.Engine.Data.UserDevice ud)
        {
            var si = Strings.Instance;
            if (ud != null && ud.VendorId == 0x057E)
            {
                if (ud.ProdId == 0x0306 || ud.ProdId == 0x0330) return si.Mapping_NunchukShake;
                return si.Mapping_LeftJoyConShake;
            }
            return si.Mapping_AuxMotionShake;
        }

        /// <summary>Contextual display label for the "Motion Accel L"
        /// aux-accelerometer passthrough descriptor (#199 follow-up). Same
        /// device resolution as <see cref="ResolveMotionLeanAuxName"/>.</summary>
        internal static string ResolveMotionAccelAuxName(PadForge.Engine.Data.UserDevice ud)
        {
            var si = Strings.Instance;
            if (ud != null && ud.VendorId == 0x057E)
            {
                if (ud.ProdId == 0x0306 || ud.ProdId == 0x0330) return si.Mapping_NunchukAccel;
                return si.Mapping_LeftJoyConAccel;
            }
            return si.Mapping_AuxMotionAccel;
        }

        internal static string ResolvePovDirection(string dir) => dir switch
        {
            "Up" => Strings.Instance.POV_Up,
            "UpRight" => Strings.Instance.POV_UpRight,
            "Right" => Strings.Instance.POV_Right,
            "DownRight" => Strings.Instance.POV_DownRight,
            "Down" => Strings.Instance.POV_Down,
            "DownLeft" => Strings.Instance.POV_DownLeft,
            "Left" => Strings.Instance.POV_Left,
            "UpLeft" => Strings.Instance.POV_UpLeft,
            // Any direction held (v26): the dpad edge / click read.
            "Any" => Strings.Instance.POV_Any,
            _ => dir
        };

        /// <summary>
        /// Builds a numbered display string from a raw descriptor (e.g., "Button 0", "Axis 1",
        /// "POV 0 Up") with I/H/IH prefix support. Used when Force Raw Joystick Mode is active.
        /// </summary>
        internal static string ResolveRawNumberedText(string descriptor)
        {
            string s = descriptor;
            string prefix = SplitLegacyPrefix(ref s);

            // Bundled motion-passthrough descriptors carry no integer index.
            if (s.StartsWith("Motion ", System.StringComparison.Ordinal))
            {
                var siM = Strings.Instance;
                string sub = s.Substring(7).Trim();
                if (sub.Equals("Gyro",  System.StringComparison.OrdinalIgnoreCase)) return prefix + siM.Mapping_MotionGyro;
                if (sub.Equals("Accel", System.StringComparison.OrdinalIgnoreCase)) return prefix + siM.Mapping_MotionAccel;
                // Lean is offered by the picker on ANY device with an
                // accelerometer, raw-numbered class included, so leaving it
                // out here returned null and the caller's early return left
                // the row's resolved text blank on exactly those devices.
                if (sub.Equals("Lean",  System.StringComparison.OrdinalIgnoreCase)) return prefix + siM.Mapping_MotionLean;
                // #252 aux twin, symmetric with the arms above (audit
                // 2026-07-25, C10). Practically unreachable (pairs are
                // not raw-numbered class) but the family stays whole.
                if (sub.Equals("Gyro L", System.StringComparison.OrdinalIgnoreCase)) return prefix + siM.Mapping_MotionGyroAux;
                if (sub.Equals("Lean L", System.StringComparison.OrdinalIgnoreCase)) return prefix + siM.Mapping_AuxMotionLean;
                if (sub.Equals("Accel L", System.StringComparison.OrdinalIgnoreCase)) return prefix + siM.Mapping_AuxMotionAccel;
                return null;
            }

            string[] parts = s.Split(' ', System.StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 2 || !int.TryParse(parts[1], out int index))
                return null;

            string typeName = parts[0].ToLowerInvariant();
            var si = Strings.Instance;
            string display = typeName switch
            {
                "button" => string.Format(si.DevObj_Button, index),
                "axis" => string.Format(si.DevObj_AxisN, index),
                "slider" => string.Format(si.DevObj_Slider, index),
                "pov" when parts.Length >= 3 => string.Format(si.Mapping_POV_Format,
                    index, ResolvePovDirection(parts[2])),
                "pov" => string.Format(si.DevObj_POVN, index),
                _ => s
            };

            if (!string.IsNullOrEmpty(prefix))
            {
                string prefixLabel = ResolvePrefixLabel(prefix);
                if (!string.IsNullOrEmpty(prefixLabel))
                    display = $"{prefixLabel} {display}";
            }

            return display;
        }

        /// <summary>
        /// Builds the list of available input choices from a device.
        /// Returns axes, buttons, POVs (with directions), sliders,
        /// touchpad raw sources, gyro / motion, and touchpad gesture
        /// abstractions (last, after the raw layer).
        ///
        /// <para>When <paramref name="touchpadSettingsForPad"/> is
        /// supplied, gesture entries are gated by the per-pad
        /// <see cref="PadForge.Engine.Touchpad.TouchpadGestureSettings"/>.
        /// Disabled pads + disabled gesture categories + Mode
        /// (InBoxOnly / CustomOnly / Both) all hide the matching
        /// dropdown entries. Null = no gating, shows everything the
        /// device's hardware could support (the legacy behavior).</para>
        /// </summary>
        private static readonly string[] MidiNoteLetters =
            { "C", "C#", "D", "D#", "E", "F", "F#", "G", "G#", "A", "A#", "B" };

        private static readonly System.Collections.Generic.Dictionary<int, string> MidiCcNames = new()
        {
            [1] = "Mod Wheel", [2] = "Breath", [4] = "Foot Pedal",
            [5] = "Portamento Time", [7] = "Volume", [8] = "Balance",
            [10] = "Pan", [11] = "Expression", [64] = "Sustain",
            [65] = "Portamento", [66] = "Sostenuto", [67] = "Soft Pedal",
            [71] = "Resonance", [74] = "Brightness", [91] = "Reverb", [93] = "Chorus",
        };

        /// <summary>Emits the full MIDI namespace as input choices: notes as
        /// buttons ("Midi Note N"), CCs ("Midi CC N"), and pitch bend.</summary>
        private static void AddMidiChoices(System.Collections.Generic.List<InputChoice> list, Strings si)
        {
            for (int n = 0; n < PadForge.Engine.MidiInputState.NoteCount; n++)
            {
                string noteName = $"{MidiNoteLetters[n % 12]}{n / 12 - 1}";
                list.Add(new InputChoice
                {
                    Descriptor = $"Midi Note {n}",
                    DisplayName = string.Format(si.Mapping_MidiNote_Format, n, noteName),
                });
            }
            for (int c = 0; c < PadForge.Engine.MidiInputState.CcCount; c++)
            {
                string display = MidiCcNames.TryGetValue(c, out string nm)
                    ? string.Format(si.Mapping_MidiCcNamed_Format, c, nm)
                    : string.Format(si.Mapping_MidiCc_Format, c);
                // Absolute value (fader/knob), then the two relative-encoder
                // pulse buttons (endless rotary → up/down).
                list.Add(new InputChoice { Descriptor = $"Midi CC {c}", DisplayName = display });
                list.Add(new InputChoice { Descriptor = $"Midi CC {c} Up", DisplayName = string.Format(si.Mapping_MidiCcUp_Format, c) });
                list.Add(new InputChoice { Descriptor = $"Midi CC {c} Down", DisplayName = string.Format(si.Mapping_MidiCcDown_Format, c) });
            }
            list.Add(new InputChoice { Descriptor = "Midi Pitch Bend", DisplayName = si.Mapping_MidiPitchBend });
        }

        /// <summary>Emits every key an analog keyboard can report (#468): its
        /// layout's keys for the polled families and the keypad, the full
        /// keyboard for the families that report by key code.</summary>
        private static void AddAnalogKeyChoices(System.Collections.Generic.List<InputChoice> list, UserDevice ud)
        {
            foreach (int code in PadForge.Common.Input.AnalogKeyboardRuntime.KeysFor(ud))
            {
                list.Add(new InputChoice
                {
                    Descriptor = PadForge.Engine.Common.Mapping.SourceCoercion.AnalogKeyDescriptor(code),
                    DisplayName = AnalogKeyDisplayName(code),
                });
            }
        }

        /// <summary>The name of an analog key code (#468): the key's US
        /// legend through the macro editor's localized virtual key names, the
        /// references' positional convention, with the keys that have no
        /// virtual key named here.</summary>
        internal static string AnalogKeyDisplayName(int code)
        {
            var s = Strings.Instance;
            int vk = PadForge.Engine.Common.AnalogKeyboard.AnalogKeyCodes.UsVirtualKey(code);
            if (vk != 0 && System.Enum.IsDefined(typeof(PadForge.Common.VirtualKey), vk))
                return ViewModels.MacroAction.VirtualKeyDisplayName((PadForge.Common.VirtualKey)vk);
            if (code == PadForge.Engine.Common.AnalogKeyboard.AnalogKeyCodes.NumpadEnter)
                return string.Format(s.Key_Numpad, s.Key_Enter);
            if (code == PadForge.Engine.Common.AnalogKeyboard.AnalogKeyCodes.Fn)
                return "Fn";
            if (code == PadForge.Engine.Common.AnalogKeyboard.AnalogKeyCodes.IntlHash)
                return s.AnalogKey_IntlHash;
            if (code == PadForge.Engine.Common.AnalogKeyboard.AnalogKeyCodes.IntlBackslash)
                return s.AnalogKey_IntlBackslash;
            switch (code)
            {
                case PadForge.Engine.Common.AnalogKeyboard.AnalogKeyCodes.NumpadEqual:
                    return string.Format(s.Key_Numpad, "=");
                case PadForge.Engine.Common.AnalogKeyboard.AnalogKeyCodes.IntlRo: return s.AnalogKey_IntlRo;
                case PadForge.Engine.Common.AnalogKeyboard.AnalogKeyCodes.IntlYen: return s.AnalogKey_IntlYen;
                case PadForge.Engine.Common.AnalogKeyboard.AnalogKeyCodes.KatakanaHiragana: return s.AnalogKey_KatakanaHiragana;
                case PadForge.Engine.Common.AnalogKeyboard.AnalogKeyCodes.Henkan: return s.AnalogKey_Henkan;
                case PadForge.Engine.Common.AnalogKeyboard.AnalogKeyCodes.Muhenkan: return s.AnalogKey_Muhenkan;
                case PadForge.Engine.Common.AnalogKeyboard.AnalogKeyCodes.Hangul: return s.AnalogKey_Hangul;
                case PadForge.Engine.Common.AnalogKeyboard.AnalogKeyCodes.Hanja: return s.AnalogKey_Hanja;
                case PadForge.Engine.Common.AnalogKeyboard.AnalogKeyCodes.LeftSpace: return s.AnalogKey_LeftSpace;
                case PadForge.Engine.Common.AnalogKeyboard.AnalogKeyCodes.RightSpace: return s.AnalogKey_RightSpace;
                case PadForge.Engine.Common.AnalogKeyboard.AnalogKeyCodes.CenterFn: return s.AnalogKey_CenterFn;
                case PadForge.Engine.Common.AnalogKeyboard.AnalogKeyCodes.RightFn: return s.AnalogKey_RightFn;
            }
            // The SayoDevice O3C's three unlabeled keys, "Key 1" to "Key 3" as
            // HallJoy labels them.
            if (code >= PadForge.Engine.Common.AnalogKeyboard.AnalogKeyCodes.PadKey1
                && code <= PadForge.Engine.Common.AnalogKeyboard.AnalogKeyCodes.PadKey3)
                return string.Format(s.AnalogKey_Code_Format,
                    code - PadForge.Engine.Common.AnalogKeyboard.AnalogKeyCodes.PadKey1 + 1);
            int position = PadForge.Engine.Common.AnalogKeyboard.AnalogKeyCodes.PositionNumber(code);
            if (position >= 0)
                return string.Format(s.AnalogKey_Position_Format, position);
            int oem = PadForge.Engine.Common.AnalogKeyboard.AnalogKeyCodes.OemNumber(code);
            if (oem > 0)
                return string.Format(s.AnalogKey_Extra_Format, oem);
            return string.Format(s.AnalogKey_Code_Format,
                "0x" + code.ToString("X3", System.Globalization.CultureInfo.InvariantCulture));
        }

        /// <summary>Says under each of a mouse's input families what it does
        /// (#600), in the Source picker's mouse group, and marks the families
        /// a Preview can show: Mouse Speed, Mouse Position, the travel
        /// family and the wheels. Mouse Scroll says what it does and has no
        /// Preview, since it holds nothing to show.</summary>
        internal static void DescribeMouseFamilies(System.Collections.Generic.List<InputChoice> list)
        {
            var si = Strings.Instance;
            foreach (var c in list)
            {
                switch (c.Descriptor)
                {
                    case "Axis 0":
                    case "Axis 1":
                        c.Description = si.Mapping_MouseSpeed_Description;
                        c.PreviewFamily = InputChoice.PreviewSpeed;
                        break;
                    case "Axis 2":
                        c.Description = si.Mapping_MouseScroll_Description;
                        break;
                    case "Mouse Position X":
                    case "Mouse Position Y":
                        c.Description = si.Mapping_MousePosition_Description;
                        c.PreviewFamily = InputChoice.PreviewPosition;
                        break;
                    case PadForge.Engine.Common.Mapping.SourceCoercion.MouseTravelXDescriptor:
                    case PadForge.Engine.Common.Mapping.SourceCoercion.MouseTravelYDescriptor:
                        c.Description = si.Mapping_MouseTravel_Description;
                        c.PreviewFamily = InputChoice.PreviewTravel;
                        break;
                    case PadForge.Engine.Common.Mapping.SourceCoercion.WheelTravelDescriptor:
                        c.Description = si.Mapping_WheelTravel_Description;
                        c.PreviewFamily = InputChoice.PreviewWheel;
                        break;
                    case PadForge.Engine.Common.Mapping.SourceCoercion.WheelTravelSidewaysDescriptor:
                        c.Description = si.Mapping_WheelTravelSideways_Description;
                        c.PreviewFamily = InputChoice.PreviewWheel;
                        break;
                }
            }
        }

        internal static InputChoice[] BuildInputChoices(UserDevice ud,
            System.Func<int, PadForge.Engine.Touchpad.TouchpadGestureSettings> touchpadSettingsForPad = null,
            System.Func<PadForge.Engine.Mouse.MouseGestureSettings> mouseGestureSettings = null)
        {
            var list = new System.Collections.Generic.List<InputChoice>();

            if (ud == null)
                return list.ToArray();

            var si = Strings.Instance;

            // MIDI input devices expose the whole MIDI namespace, listed
            // here (no DeviceObjects, no config): all 128 notes, all 128
            // CCs, and pitch bend. The descriptors resolve through the
            // "Midi ..." family in SourceCoercion against CustomInputState.Midi.
            if (ud.CapType == PadForge.Engine.InputDeviceType.Midi)
            {
                AddMidiChoices(list, si);
                return list.ToArray();
            }

            // Analog keyboards (#468) publish their keys on their own
            // sub-state, the MIDI pattern: every key the keyboard can report,
            // named for its legend, resolving through the "Analog Key N"
            // family in SourceCoercion.
            if (ud.CapType == PadForge.Engine.InputDeviceType.AnalogKeyboard)
            {
                AddAnalogKeyChoices(list, ud);
                return list.ToArray();
            }

            var objects = ObjectsOf(ud);
            if (objects != null && objects.Length > 0)
            {
                bool useRaw = UseRawNumberedNaming(ud);

                foreach (var obj in objects)
                {
                    if (!obj.IsAxis || obj.IsSlider) continue;
                    string descriptor = $"Axis {obj.InputIndex}";
                    string display = useRaw
                        ? string.Format(si.DevObj_AxisN, obj.InputIndex)
                        : LocalizeObjectName(obj.Name);
                    list.Add(new InputChoice { Descriptor = descriptor, DisplayName = display });
                }

                foreach (var obj in objects)
                {
                    if (!obj.IsSlider) continue;
                    string descriptor = $"Slider {obj.InputIndex}";
                    string display = useRaw
                        ? string.Format(si.DevObj_Slider, obj.InputIndex)
                        : LocalizeObjectName(obj.Name);
                    list.Add(new InputChoice { Descriptor = descriptor, DisplayName = display });
                }

                foreach (var obj in objects)
                {
                    if (!obj.IsButton) continue;
                    string descriptor = $"Button {obj.InputIndex}";
                    string display = useRaw
                        ? string.Format(si.DevObj_Button, obj.InputIndex)
                        : LocalizeObjectName(obj.Name);
                    list.Add(new InputChoice { Descriptor = descriptor, DisplayName = display });
                }

                string[] povDirs = { "Up", "Right", "Down", "Left" };
                foreach (var obj in objects)
                {
                    if (!obj.IsPov) continue;
                    foreach (string dir in povDirs)
                    {
                        string descriptor = $"POV {obj.InputIndex} {dir}";
                        string dirDisplay = ResolvePovDirection(dir);
                        string display = useRaw || obj.Name != "D-Pad"
                            ? string.Format(si.Mapping_POV_Format, obj.InputIndex, dirDisplay)
                            : $"{LocalizeObjectName(obj.Name)} {dirDisplay}";
                        list.Add(new InputChoice { Descriptor = descriptor, DisplayName = display });
                    }
                }
            }
            else
            {
                // No object list, so the record's counts and positions say
                // which inputs there are. A gamepad, a mouse and a keyboard
                // have the names every one of their kind gives them, and any
                // other device has its numbers.
                var names = NamesOf(ud);
                void Add(string descriptor) => list.Add(new InputChoice
                {
                    Descriptor = descriptor,
                    DisplayName = ResolveDescriptorText(descriptor, names) ?? ResolveRawNumberedText(descriptor),
                });

                // The sparse slot list, for the same reason the buttons use
                // one below: a pad whose report layout numbers axes it has no
                // hardware for (a Move Navigation carries the DualShock 3's
                // numbering without its right stick, R2, Square, Triangle or
                // R1) must not offer those as mappable inputs.
                //
                // Live positions when connected, the recorded ones otherwise,
                // so a slot keeps its number across the boundary. A device
                // never seen online reaches the dense range below.
                var sparseAxes = ud.Device?.SupportedAxisIndices;
                if (sparseAxes == null || sparseAxes.Length == 0) sparseAxes = ud.CapAxisIndices;
                if (sparseAxes != null && sparseAxes.Length > 0)
                    foreach (int i in sparseAxes) Add($"Axis {i}");
                else
                    for (int i = 0; i < ud.CapAxeCount; i++) Add($"Axis {i}");

                // The sparse slot list, so devices that populate only
                // specific slots (e.g., TouchpadOverlayDevice with just slot
                // 16, or the touchpad-only WebControllerDevice) don't surface
                // phantom raw "Button N" entries for every slot between 0 and
                // the highest populated index.
                //
                // Live positions when the device is connected, the positions
                // UserDevice recorded when it last was otherwise. The picker
                // used to renumber every button the moment a device went
                // offline (discussion #344). Only a device never seen online
                // reaches the dense range below.
                // Same split as the Devices picker: a live empty set is an
                // answer, a live null is not.
                var sparse = ud.Device?.SupportedButtonIndices;
                if (sparse == null)
                {
                    sparse = ud.CapButtonIndices;
                    if (sparse != null && sparse.Length == 0) sparse = null;
                }
                if (sparse != null)
                    foreach (int i in sparse) Add($"Button {i}");
                else
                {
                    int btnCount = System.Math.Max(ud.CapButtonCount, ud.RawButtonCount);
                    for (int i = 0; i < btnCount; i++) Add($"Button {i}");
                }

                for (int i = 0; i < ud.CapPovCount; i++)
                    foreach (string dir in new[] { "Up", "Right", "Down", "Left" }) Add($"POV {i} {dir}");
            }

            // The abstract "Gamepad ..." names (issue #9) are offered only in
            // the "(Any device)" group (BuildDeviceAgnosticChoices). Each one
            // re-spells a read this group already lists under the device's
            // own name ("Gamepad A" is Button 0, listed as A), so a copy here
            // showed every name twice and stayed visible when the picker's
            // device filter hid "(Any device)". A stored source that pins one
            // of them to this device selects the device's own entry for the
            // same read instead (FindChoiceOnDevice).
            //
            // The whole-stick compound sources below are different. Nothing
            // else in this group reads them, and an entry here is the only
            // way to pin one to this controller, so they stay, on a gamepad
            // read through SDL's normalized mapping (not a force-raw device).
            if (ud.CapType == PadForge.Engine.InputDeviceType.Gamepad && !UseRawNumberedNaming(ud))
            {
                // Gate each compound source on the stick axes it reads. The
                // raw blocks above already asked the device which slots it
                // populates, so membership in what they emitted IS the
                // capability answer: a pad without a right stick has none to
                // flick or ring. A pad this app has never seen online reports
                // no slots at all, and an empty surface keeps the dense
                // behavior, the never-seen fallback the raw blocks take.
                var emittedAxes = new System.Collections.Generic.HashSet<string>(
                    System.StringComparer.Ordinal);
                foreach (var c in list)
                {
                    if (c?.Descriptor != null
                        && c.Descriptor.StartsWith("Axis ", System.StringComparison.Ordinal))
                        emittedAxes.Add(c.Descriptor);
                }
                bool AxisSupported(string canonical)
                    => emittedAxes.Count == 0 || emittedAxes.Contains(canonical);

                // Flick stick (#225): whole-stick mouse-turn inputs. Map one
                // to Mouse X on a keyboard/mouse slot. The engine resolves
                // the stick axes per device through the Gamepad alias table
                // and the tuning rides the Flick Stick card in the Sticks
                // group. Each compound source reads a PAIR of canonical axes.
                // A Wii Balance Board's load cells come on those axes, and it
                // has no stick.
                bool leftStickOk = !ud.IsBalanceBoard && AxisSupported("Axis 0") && AxisSupported("Axis 1");
                bool rightStickOk = !ud.IsBalanceBoard && AxisSupported("Axis 3") && AxisSupported("Axis 4");
                if (rightStickOk)
                    list.Add(new InputChoice { Descriptor = PadForge.Engine.Common.Mapping.SourceCoercion.FlickStickRightDescriptor, DisplayName = si.Mapping_FlickStickRight });
                if (leftStickOk)
                    list.Add(new InputChoice { Descriptor = PadForge.Engine.Common.Mapping.SourceCoercion.FlickStickLeftDescriptor,  DisplayName = si.Mapping_FlickStickLeft });

                // Stick deflection rings (translator v17): whole-stick
                // magnitude reads, same gamepad gate and pair resolution
                // as flick stick. Under the controller they are its own
                // inputs, so they carry no Gamepad prefix (ResolveGamepadText
                // names a bound row the same way).
                if (leftStickOk)
                    list.Add(new InputChoice { Descriptor = PadForge.Engine.Common.Mapping.SourceCoercion.LeftStickRingDescriptor,  DisplayName = ResolveGamepadText(PadForge.Engine.Common.Mapping.SourceCoercion.LeftStickRingDescriptor, anyDevice: false) });
                if (rightStickOk)
                    list.Add(new InputChoice { Descriptor = PadForge.Engine.Common.Mapping.SourceCoercion.RightStickRingDescriptor, DisplayName = ResolveGamepadText(PadForge.Engine.Common.Mapping.SourceCoercion.RightStickRingDescriptor, anyDevice: false) });

                // Capacitive sensors (the fork's SDL_GetGamepadCapSense: the
                // Steam Deck's stick tops, the 2026 Steam Controller's stick
                // tops and grips). The same rule as the rings: nothing else in
                // this group reads them, so an entry here is the only way to
                // pin one to this pad, and it carries no Gamepad prefix. Only
                // the channels the pad has (UserDevice.CapSenseChannelMask),
                // which is also what the Valve automap binds.
                foreach (var (capDesc, channel) in PadForge.Engine.Common.Mapping.SourceCoercion.CapSenseTable)
                {
                    if ((ud.CapSenseChannelMask & (1 << channel)) == 0) continue;
                    string capLabel = ResolveGamepadText(capDesc, anyDevice: false);
                    if (capLabel != null)
                        list.Add(new InputChoice { Descriptor = capDesc, DisplayName = capLabel });
                }
            }

            // Touchpad raw sources (per-finger axes + click) for devices
            // with HasTouchpad or Touchpad type. Distinct from the
            // higher-level gesture entries below. These are direct
            // hardware reads (X / Y / Down per finger, Click). Gesture
            // entries are HARDWARE ABSTRACTIONS that live after the
            // gyro/motion block at the bottom of the picker, since
            // their semantics + per-pad enable toggles put them in
            // a different conceptual layer than the raw axes.
            //
            // Click is dropped only for PTP system touchpads (laptop
            // trackpads enumerated via Raw Input) which have no click
            // button. They're uniquely identified by IsTouchpad &&
            // Device == null. PrecisionTouchpadReader handles them
            // directly without attaching an ISdlInputDevice wrapper.
            // Every other touchpad-capable device (DualSense, DS4,
            // web touchpad, overlay) has a wrapper and a click.
            if (ud.HasTouchpad || ud.IsTouchpad)
            {
                // One raw-axis block per touchpad surface the device exposes.
                // Descriptors stay 0-based internally ("Touchpad 0 Finger 0 X",
                // "Touchpad 1 Finger 0 X" for a second pad). The display names
                // built below are 1-based. Multi-touchpad devices (Steam
                // Controller 2026 / Steam Deck / original Steam Controller) get
                // a block per pad. Pad count comes from the live device
                // snapshot, mirroring AddTouchpadGestureChoices. Absent a
                // wrapper it stays a single pad.
                // Pad + finger counts come from the live snapshot when the
                // device is online (authoritative), else from the persisted
                // Cap* values so a powered-off controller keeps the right shape
                // instead of collapsing to one pad / two fingers. SDL enumerates
                // the real per-pad finger count (SDL_GetNumGamepadTouchpadFingers):
                // the Steam Controller 2026 reports 1 finger per pad, DualSense 2.
                // Emitting a fixed two-finger block produced a dead "finger 2" on
                // single-finger pads, so gate each finger on the actual count.
                // Published snapshot (see the sole-reader pooling contract).
                // Persisted Cap* counts remain the fallback.
                CustomInputState tpState = ud.InputState;

                int numPads = (tpState?.Touchpads != null && tpState.Touchpads.Length > 0)
                    ? tpState.Touchpads.Length
                    : (ud.CapTouchpadCount > 0 ? ud.CapTouchpadCount : 1);

                int FingerCount(int p)
                {
                    if (tpState?.Touchpads != null && p < tpState.Touchpads.Length && tpState.Touchpads[p] != null)
                        return tpState.Touchpads[p].MaxFingers;
                    if (ud.CapTouchpadFingerCounts != null && p < ud.CapTouchpadFingerCounts.Length)
                        return ud.CapTouchpadFingerCounts[p];
                    return 2; // legacy fallback for configs predating per-pad finger persistence
                }

                // Display names spell out both pad and finger explicitly
                // ("Touchpad 1 Finger 1 X"), 1-based for humans while the
                // descriptor stays 0-based internally. Uniform for single-
                // and multi-pad devices, so a DualSense reads
                // "Touchpad 1 Finger 1 X / Touchpad 1 Finger 2 X" and the
                // Steam Controller 2026 reads "Touchpad 1 Finger 1 X /
                // Touchpad 2 Finger 1 X". One row per finger the pad
                // actually reports (FingerCount), so single-finger pads
                // don't list a dead second finger.
                // A laptop trackpad has NO pressure sensor. The HID PTP spec
                // carries a tip switch, contact ID and X/Y, and no pressure
                // usage, so PrecisionTouchpadReader synthesizes the field as
                // "1.0 while the finger is down, else 0.0". Offering it as an
                // analog axis therefore shipped an exact duplicate of
                // "Finger N Down" wearing a different name, plus nine windowed
                // pressure zones that can only ever read fully-in or fully-out.
                // Tablet descriptors report pressure support explicitly.
                bool ptpNoPressure = !ud.SupportsTouchpadPressure;

                for (int p = 0; p < numPads; p++)
                {
                    int fingers = FingerCount(p);
                    for (int f = 0; f < fingers; f++)
                    {
                        list.Add(new InputChoice { Descriptor = $"Touchpad {p} Finger {f} X",        DisplayName = string.Format(si.Mapping_TouchpadFingerX_Format,        p + 1, f + 1) });
                        list.Add(new InputChoice { Descriptor = $"Touchpad {p} Finger {f} Y",        DisplayName = string.Format(si.Mapping_TouchpadFingerY_Format,        p + 1, f + 1) });
                        list.Add(new InputChoice { Descriptor = $"Touchpad {p} Finger {f} Down",     DisplayName = string.Format(si.Mapping_TouchpadFingerTouch_Format,    p + 1, f + 1) });
                        if (!ptpNoPressure)
                        {
                            list.Add(new InputChoice { Descriptor = $"Touchpad {p} Finger {f} Pressure", DisplayName = string.Format(si.Mapping_TouchpadFingerPressure_Format, p + 1, f + 1) });
                            // Windowed Pressure (#239): the nine zone reads,
                            // offered per pad and finger with NO single-pad
                            // gate (unlike the v18 halves below): the
                            // five-zone DS3-sim lives per physical pad, so a
                            // Steam Controller needs the zones on both pads
                            // (left pad = D-pad, right pad = face buttons).
                            // Display names match ResolveDescriptorText
                            // exactly (the mirror-closure convention).
                            foreach (var w in TouchpadPressureZoneTokens)
                                list.Add(new InputChoice
                                {
                                    Descriptor = $"Touchpad {p} Finger {f} Pressure {w}",
                                    DisplayName = string.Format(si.Mapping_TouchpadFingerPressure_Format, p + 1, f + 1)
                                        + " (" + TouchpadPressureZonePhrase(w) + ")",
                                });
                        }
                        // Region-windowed halves (#9 B-1): only single-pad
                        // devices (DS4 / DualSense) offer them. Their one
                        // physical pad is what Steam splits into left/right
                        // halves. A multi-pad device has a real pad per
                        // half, so the windowed variants would be noise.
                        if (numPads == 1)
                        {
                            list.Add(new InputChoice { Descriptor = $"Touchpad {p} Finger {f} X Left",     DisplayName = string.Format(si.Mapping_TouchpadFingerXLeft_Format,      p + 1, f + 1) });
                            list.Add(new InputChoice { Descriptor = $"Touchpad {p} Finger {f} X Right",    DisplayName = string.Format(si.Mapping_TouchpadFingerXRight_Format,     p + 1, f + 1) });
                            list.Add(new InputChoice { Descriptor = $"Touchpad {p} Finger {f} Y Left",     DisplayName = string.Format(si.Mapping_TouchpadFingerYLeft_Format,      p + 1, f + 1) });
                            list.Add(new InputChoice { Descriptor = $"Touchpad {p} Finger {f} Y Right",    DisplayName = string.Format(si.Mapping_TouchpadFingerYRight_Format,     p + 1, f + 1) });
                            list.Add(new InputChoice { Descriptor = $"Touchpad {p} Finger {f} Down Left",  DisplayName = string.Format(si.Mapping_TouchpadFingerTouchLeft_Format,  p + 1, f + 1) });
                            list.Add(new InputChoice { Descriptor = $"Touchpad {p} Finger {f} Down Right", DisplayName = string.Format(si.Mapping_TouchpadFingerTouchRight_Format, p + 1, f + 1) });
                            // v18 windows (G2): vertical halves + diamond
                            // quadrants, same single-pad rule as the halves
                            // above. Display matches ResolveDescriptorText.
                            foreach (var w in new[] { "Upper", "Lower", "North", "South", "East", "West" })
                                list.Add(new InputChoice
                                {
                                    Descriptor = $"Touchpad {p} Finger {f} Down {w}",
                                    DisplayName = string.Format(si.Mapping_TouchpadFingerTouch_Format, p + 1, f + 1)
                                        + " (" + TouchpadWindowPhrase(w) + ")",
                                });
                        }
                    }

                    // Absolute pointer (#9 B-15): one pair per pad (finger 0
                    // owns the pointer, so no per-finger rows), plus the
                    // single-pad half windows, mirroring the Finger family's
                    // halves rule above.
                    list.Add(new InputChoice { Descriptor = $"Touchpad {p} Pointer X", DisplayName = string.Format(si.Mapping_TouchpadPointerX_Format, p + 1) });
                    list.Add(new InputChoice { Descriptor = $"Touchpad {p} Pointer Y", DisplayName = string.Format(si.Mapping_TouchpadPointerY_Format, p + 1) });
                    if (numPads == 1)
                    {
                        list.Add(new InputChoice { Descriptor = $"Touchpad {p} Pointer X Left",  DisplayName = string.Format(si.Mapping_TouchpadPointerXLeft_Format,  p + 1) });
                        list.Add(new InputChoice { Descriptor = $"Touchpad {p} Pointer X Right", DisplayName = string.Format(si.Mapping_TouchpadPointerXRight_Format, p + 1) });
                        list.Add(new InputChoice { Descriptor = $"Touchpad {p} Pointer Y Left",  DisplayName = string.Format(si.Mapping_TouchpadPointerYLeft_Format,  p + 1) });
                        list.Add(new InputChoice { Descriptor = $"Touchpad {p} Pointer Y Right", DisplayName = string.Format(si.Mapping_TouchpadPointerYRight_Format, p + 1) });
                    }
                }

                // Touchpad click is a SINGLE SDL button (SDL_GAMEPAD_BUTTON_TOUCHPAD
                // -> Buttons[16], surfaced as "Touchpad Click" in the button list).
                // SDL defines it once with no per-pad numbering, so emit exactly one
                // click descriptor, never "Touchpad 1 Click". A multi-pad device's
                // second physical click surfaces as its own gamepad button (MISC2).
                if (ud.SupportsTouchpadClick)
                {
                    list.Add(new InputChoice { Descriptor = "Touchpad 0 Click", DisplayName = si.Mapping_TouchpadClick });
                    // Windowed clicks (v18, G2): click AND finger 0 inside
                    // the window, single-pad devices only (the halves rule).
                    // Pad 0 in the per-device context stays unnumbered, the
                    // plain click's convention. ResolveDescriptorText emits
                    // the same shape.
                    if (numPads == 1)
                        foreach (var w in new[] { "Left", "Right", "Upper", "Lower" })
                            list.Add(new InputChoice
                            {
                                Descriptor = $"Touchpad 0 Click {w}",
                                DisplayName = si.Mapping_TouchpadClick + " (" + TouchpadWindowPhrase(w) + ")",
                            });
                }
            }

            // Gyro sources (for devices with a gyroscope sensor). SDL3
            // surfaces gyro uniformly across DS4 / DualSense / Switch Pro /
            // Switch 2 Pro / Joy-Con / Steam Controller / Steam Deck / any
            // third-party pad whose driver exposes SDL_SENSOR_GYRO.
            if (ud.HasGyro)
            {
                list.Add(new InputChoice { Descriptor = "Gyro Pitch",      DisplayName = si.Mapping_GyroPitch });
                list.Add(new InputChoice { Descriptor = "Gyro Yaw",        DisplayName = si.Mapping_GyroYaw });
                list.Add(new InputChoice { Descriptor = "Gyro Roll",       DisplayName = si.Mapping_GyroRoll });
                list.Add(new InputChoice { Descriptor = "Gyro Horizontal", DisplayName = si.Mapping_GyroHorizontal });
            }

            // Gravity-tilt pairs (#292): lean (fixed 90-degree envelope)
            // and tilt (the adjustable Gyro Tilt card). Gated on HasAccel,
            // not HasGyro, because they read the accelerometer's gravity
            // direction: a bare Wii Remote has accel and no gyro and still
            // tilts. Listed here beside the rate family so the "Gyro ..."
            // names sort together in a device's own group. The (Any device)
            // group carries them too, like the rest of the gyro family.
            if (ud.HasAccel)
            {
                list.Add(new InputChoice { Descriptor = PadForge.Engine.Common.Mapping.SourceCoercion.GyroLeanXDescriptor, DisplayName = si.Mapping_GyroLeanX });
                list.Add(new InputChoice { Descriptor = PadForge.Engine.Common.Mapping.SourceCoercion.GyroLeanYDescriptor, DisplayName = si.Mapping_GyroLeanY });
                list.Add(new InputChoice { Descriptor = PadForge.Engine.Common.Mapping.SourceCoercion.GyroTiltXDescriptor, DisplayName = si.Mapping_GyroTiltX });
                list.Add(new InputChoice { Descriptor = PadForge.Engine.Common.Mapping.SourceCoercion.GyroTiltYDescriptor, DisplayName = si.Mapping_GyroTiltY });
            }

            // Aux gyro (#252): the LEFT half of a combined Joy-Con pair,
            // whose rates are a second physical sensor (the primary gyro
            // above is the right half). Gated on its own capability, so it
            // appears only for a paired device that actually reports
            // SDL_SENSOR_GYRO_L.
            if (ud.HasGyroAux)
            {
                list.Add(new InputChoice { Descriptor = PadForge.Engine.Common.Mapping.SourceCoercion.GyroAuxPitchDescriptor, DisplayName = si.Mapping_GyroAuxPitch });
                list.Add(new InputChoice { Descriptor = PadForge.Engine.Common.Mapping.SourceCoercion.GyroAuxYawDescriptor,   DisplayName = si.Mapping_GyroAuxYaw });
                list.Add(new InputChoice { Descriptor = PadForge.Engine.Common.Mapping.SourceCoercion.GyroAuxRollDescriptor,  DisplayName = si.Mapping_GyroAuxRoll });
                list.Add(new InputChoice { Descriptor = PadForge.Engine.Common.Mapping.SourceCoercion.GyroAuxHorizontalDescriptor, DisplayName = si.Mapping_GyroAuxHorizontal });

                // Explicit right-half family (#271 item 6). Offered only on
                // a pair, because that is where it differs from the bare
                // names: the bare "Gyro ..." sources on a pair read the
                // FUSED stream, so the raw right half gets its own rows,
                // symmetric with the left ones above.
                list.Add(new InputChoice { Descriptor = PadForge.Engine.Common.Mapping.SourceCoercion.GyroRPitchDescriptor, DisplayName = si.Mapping_GyroRPitch });
                list.Add(new InputChoice { Descriptor = PadForge.Engine.Common.Mapping.SourceCoercion.GyroRYawDescriptor,   DisplayName = si.Mapping_GyroRYaw });
                list.Add(new InputChoice { Descriptor = PadForge.Engine.Common.Mapping.SourceCoercion.GyroRRollDescriptor,  DisplayName = si.Mapping_GyroRRoll });
                list.Add(new InputChoice { Descriptor = PadForge.Engine.Common.Mapping.SourceCoercion.GyroRHorizontalDescriptor, DisplayName = si.Mapping_GyroRHorizontal });
            }

            // Bundled motion-passthrough sources. Marker descriptors that
            // bind the device's full 3-axis sensor stream to a virtual
            // controller's MotionGyro / MotionAccel target. Lets users
            // re-add a deleted Motion row from the picker, and is what
            // CreateDefaultPadSetting + EnsureMotionRows write at auto-
            // map time.
            if (ud.HasGyro)
                list.Add(new InputChoice { Descriptor = "Motion Gyro",  DisplayName = si.Mapping_MotionGyro });
            if (ud.HasAccel)
                list.Add(new InputChoice { Descriptor = "Motion Accel", DisplayName = si.Mapping_MotionAccel });
            // Aux accelerometer passthrough (#199 follow-up): sources the
            // slot's IMU stream from the Nunchuk / left Joy-Con instead of
            // the body. One internal descriptor, contextual display label.
            if (ud.HasAccelAux)
                list.Add(new InputChoice { Descriptor = PadForge.Engine.Data.MappingSetMigrator.MotionAccelAuxSourceDescriptor, DisplayName = ResolveMotionAccelAuxName(ud) });
            // Aux GYRO passthrough (#252): the gyro twin of the row above,
            // so a slot can stream the left Joy-Con's full rate vector to
            // DSU / a virtual DualSense instead of the right half's.
            if (ud.HasGyroAux)
                list.Add(new InputChoice { Descriptor = PadForge.Engine.Data.MappingSetMigrator.MotionGyroAuxSourceDescriptor, DisplayName = Strings.Instance.Mapping_MotionGyroAux });

            // Absolute cursor-position sources (#107). The cursor is system-wide,
            // read from SourceCoercion.MouseCursorProvider regardless of device, but
            // we list it under the mouse (always online) so the source's device
            // binding stays stable instead of riding a pad that can disconnect.
            if (ud.CapType == PadForge.Engine.InputDeviceType.Mouse)
            {
                list.Add(new InputChoice { Descriptor = "Mouse Position X", DisplayName = si.Mapping_MousePositionX });
                list.Add(new InputChoice { Descriptor = "Mouse Position Y", DisplayName = si.Mapping_MousePositionY });
                // Mouse steering (#600): this mouse's own raw travel, added
                // up and held as a wheel's position. Every kind of mouse row
                // carries the counts (CustomInputState.MouseRawDX and
                // MouseRawDY): a single mouse, All Mice (Merged), a mouse
                // bound to WinUSB, a TouchSense mouse, a touchpad's mouse and
                // a Remote Link peer's.
                list.Add(new InputChoice { Descriptor = PadForge.Engine.Common.Mapping.SourceCoercion.MouseTravelXDescriptor, DisplayName = si.Mapping_MouseTravelX });
                list.Add(new InputChoice { Descriptor = PadForge.Engine.Common.Mapping.SourceCoercion.MouseTravelYDescriptor, DisplayName = si.Mapping_MouseTravelY });
                // The scroll wheels held as a position (#600), in the wheels'
                // own units. Every mouse reader carries the wheel's
                // (CustomInputState.MouseRawWheel). The sideways wheel's
                // (MouseRawWheelH) comes from the Raw Input mouse, All Mice
                // (Merged) and a mouse bound to WinUSB, and not from a
                // touchpad's mouse or a TouchSense mouse, whose readers hand
                // one wheel (ISdlInputDevice.ReadsSidewaysWheel). A Remote Link
                // peer's mouse has what its reader on that PC hands. A mouse
                // that is away is offered both.
                list.Add(new InputChoice { Descriptor = PadForge.Engine.Common.Mapping.SourceCoercion.WheelTravelDescriptor, DisplayName = si.Mapping_WheelTravel });
                if (ud.Device?.ReadsSidewaysWheel ?? true)
                    list.Add(new InputChoice { Descriptor = PadForge.Engine.Common.Mapping.SourceCoercion.WheelTravelSidewaysDescriptor, DisplayName = si.Mapping_WheelTravelSideways });
                DescribeMouseFamilies(list);
            }

            // Wii Remote IR-camera pointer (#146). Absolute aim from the two
            // sensor-bar dots, per device (CustomInputState.Ir), so two remotes
            // keep separate pointers. Map "IR Pointer X/Y" to Mouse X/Y on a KBM
            // virtual controller to drive the cursor, or to a stick for aiming.
            if (ud.HasIrCamera)
            {
                list.Add(new InputChoice { Descriptor = "IR Pointer X", DisplayName = si.Mapping_IrPointerX });
                list.Add(new InputChoice { Descriptor = "IR Pointer Y", DisplayName = si.Mapping_IrPointerY });
                // #203: debounced "camera cannot see the sensor bar", the
                // lightgun-reload input. Button-class, so the shift-layer
                // activator dialog offers it automatically.
                list.Add(new InputChoice { Descriptor = "IR Offscreen", DisplayName = si.Mapping_IrOffscreen });
            }
            // The GunCon 2 (hifihedgehog/SDL#33 Part 9) aims at a CRT by beam
            // timing, not with a camera, but the wrapper hands its aim to the
            // same state, so the same three sources carry it under the gun's
            // names: absolute cursor on Mouse X/Y, the stick, and the reload.
            else if (ud.IsGunCon2)
            {
                list.Add(new InputChoice { Descriptor = "IR Pointer X", DisplayName = si.Mapping_GunAimX });
                list.Add(new InputChoice { Descriptor = "IR Pointer Y", DisplayName = si.Mapping_GunAimY });
                list.Add(new InputChoice { Descriptor = "IR Offscreen", DisplayName = si.Mapping_GunOffscreen });
            }

            // Wii Balance Board derived sources (#146). The four corner load cells
            // also arrive raw on the stick axes. These are the friendly derived
            // channels (total weight + center-of-gravity lean).
            if (ud.IsBalanceBoard)
            {
                list.Add(new InputChoice { Descriptor = "Balance Total Weight", DisplayName = si.Mapping_BalanceTotalWeight });
                list.Add(new InputChoice { Descriptor = "Balance Lean X",       DisplayName = si.Mapping_BalanceLeanX });
                list.Add(new InputChoice { Descriptor = "Balance Lean Y",       DisplayName = si.Mapping_BalanceLeanY });
            }

            // Right Joy-Con NIR camera cover/proximity scalar (#151). Covered =
            // bright = 1, uncovered = dark = 0, per device
            // (CustomInputState.JoyConIrIntensity). Map it to a button for
            // cover-to-press, or to a trigger for analog proximity.
            if (ud.HasJoyConIr)
                list.Add(new InputChoice { Descriptor = "IR Brightness", DisplayName = si.Mapping_JoyConIrBrightness });

            // Ring-Con on the right Joy-Con's rail (hifihedgehog/SDL#33 Part
            // 13): one source per direction, so a squeeze and a pull map to
            // separate buttons or triggers as they are. Mapping either one
            // powers the MCU that reads the ring (InputService), and relayed
            // rows arm the owner's the same way.
            if (ud.HasRingCon)
            {
                list.Add(new InputChoice { Descriptor = PadForge.Engine.Common.Mapping.SourceCoercion.RingConSqueezeDescriptor, DisplayName = si.Mapping_RingConSqueeze });
                list.Add(new InputChoice { Descriptor = PadForge.Engine.Common.Mapping.SourceCoercion.RingConPullDescriptor, DisplayName = si.Mapping_RingConPull });
            }

            // NFC tag reader (#241): the right Joy-Con / Pro Controller reads
            // NFC tags (amiibo UIDs). "Any NFC Tag" fires on any tag. Each
            // registered tag (NfcTagRegistry) is its own bindable source,
            // stable button, display name from the registry. Map to a macro
            // trigger for "tap tag -> action", or to a virtual button. The
            // reader powers only while armed (a registered tag + this pad
            // online, or a capture in progress).
            // Remote rows are INCLUDED and work end to end (#241, audit
            // 2026-07-24). The owner announces the reader on the device-list
            // v3 capability tail, and a live binding here ships a
            // SourceDemand datagram that arms the owner's MCU on its own
            // demand cadence, so a tap on the remote pad reaches this
            // mapping. UserDevice.HasNfcReader is VID/PID-computed and a
            // relayed Switch pad carries its real VID/PID, so this gate
            // answers for both local and remote rows.
            if (ud.HasNfcReader)
            {
                list.Add(new InputChoice
                {
                    Descriptor = PadForge.Engine.Common.Mapping.SourceCoercion.AnyNfcTagDescriptor,
                    DisplayName = si.Mapping_AnyNfcTag,
                });
                foreach (var tag in PadForge.Common.Input.NfcTagRegistry.Tags)
                    list.Add(new InputChoice
                    {
                        Descriptor = PadForge.Engine.Common.Mapping.SourceCoercion.NfcTagDescriptorForButton(tag.Button),
                        DisplayName = string.Format(si.Mapping_NfcTagNamed, tag.Name),
                    });
            }

            // Voice phrases (#317): pads with an embedded microphone (the
            // DualSense family, and a DualShock 4 on Bluetooth through the
            // headset in its jack, #528) hear phrases on their own surface, so the
            // picker offers "Any Voice Phrase" plus each registered phrase
            // exactly like the NFC tag family above. Standalone microphone
            // devices skip this: their phrases are named raw buttons.
            if (ud.HasVoicePhrases)
            {
                list.Add(new InputChoice
                {
                    Descriptor = PadForge.Engine.Common.Mapping.SourceCoercion.AnyVoicePhraseDescriptor,
                    DisplayName = si.Mapping_AnyVoicePhrase,
                });
                foreach (var ph in PadForge.Common.Input.VoicePhraseRegistry.Phrases)
                    list.Add(new InputChoice
                    {
                        Descriptor = PadForge.Engine.Common.Mapping.SourceCoercion.VoicePhraseDescriptorForButton(ph.Button),
                        DisplayName = string.Format(si.Mapping_VoicePhraseNamed, ph.Name),
                    });
            }

            // Joy-Con 2 optical mouse sensor (#154). Per-poll motion velocity in
            // mouse counts, per device (CustomInputState.JoyCon2MouseDX/DY),
            // scaled to feel like a real mouse's motion axes. Map to sticks,
            // scroll, buttons (threshold = the per-row deadzone), or a trigger.
            if (ud.HasJoyCon2Mouse)
            {
                list.Add(new InputChoice { Descriptor = "Mouse Motion X", DisplayName = si.Mapping_MouseMotionX });
                list.Add(new InputChoice { Descriptor = "Mouse Motion Y", DisplayName = si.Mapping_MouseMotionY });
            }
            // The WingMan Warrior's spin dial (hifihedgehog/SDL#33 Part 5)
            // rides the same lane and turns on one axis only.
            else if (ud.HasSpinDial)
            {
                list.Add(new InputChoice { Descriptor = "Mouse Motion X", DisplayName = si.Mapping_MouseMotionX });
            }

            // Gravity-lean input: tilt the controller like a wheel and the lean
            // angle drives whatever axis the user maps it to. A normal input
            // descriptor. It does NOT override the target's other sources.
            // Tuning (tilt deadzones / grip orientation) lives in the Gyro
            // group's Motion Steering card, per assigned device.
            if (ud.HasAccel)
                list.Add(new InputChoice { Descriptor = "Motion Lean", DisplayName = si.Mapping_MotionLean });

            // Aux (left-side) accelerometer lean (#199): the Nunchuk's own
            // sensor on a Nunchuk-attached Wii Remote, the left half of a
            // combined Joy-Con pair. One internal descriptor, contextual
            // display label per device.
            if (ud.HasAccelAux)
                list.Add(new InputChoice { Descriptor = PadForge.Engine.Common.Mapping.SourceCoercion.MotionLeanAuxDescriptor, DisplayName = ResolveMotionLeanAuxName(ud) });

            // Shake pair (#364, asked in #358): the accel magnitude's
            // envelope, tilt-immune, for shake-to-press bindings. Advertised
            // exactly like the lean pair: any accel gets the primary, any
            // aux accel gets the contextual twin ("Nunchuk Shake" on a Wii
            // Remote).
            if (ud.HasAccel)
                list.Add(new InputChoice { Descriptor = PadForge.Engine.Common.Mapping.SourceCoercion.MotionShakeDescriptor, DisplayName = si.Mapping_MotionShake });
            if (ud.HasAccelAux)
                list.Add(new InputChoice { Descriptor = PadForge.Engine.Common.Mapping.SourceCoercion.MotionShakeAuxDescriptor, DisplayName = ResolveMotionShakeAuxName(ud) });

            // Touchpad gesture descriptors come LAST in the per-device
            // section so they appear after raw hardware (touchpad axes,
            // gyro, motion-passthrough). They're abstractions that
            // sit on top of the raw input. Surfacing is per actual pad
            // index (multi-pad devices get per-pad listings). Per-pad
            // enable + category gating reads the stored settings that
            // InputService.PopulateAvailableInputs passes in
            // (ResolveTouchpadGestureSettingsForSlot), so disabled
            // categories don't show up in the dropdown.
            if (ud.HasTouchpad || ud.IsTouchpad)
                AddTouchpadGestureChoices(list, ud, si, touchpadSettingsForPad);

            // Mouse gestures (issue #200): each SELECTED gesture button
            // carries its own five one-shot pulses, so different buttons can
            // drive different mapping combos. Buttons come from the slot's
            // Mouse group selection, X1 where none is stored.
            // The Enabled toggle governs firing, not visibility, so a
            // disabled setup stays discoverable.
            if (ud.IsMouse)
            {
                var mgs = mouseGestureSettings?.Invoke()
                    ?? PadForge.Engine.Mouse.MouseGestureSettings.Default();
                // X1/X2 are proper button names with no locale variants.
                // Index 5 = the Custom activation (discussion #216): its
                // five pulses list whenever the Custom button is selected,
                // same selected-governs-visibility rule as the mouse rows.
                string[] mgButtonNames = { si.Mouse_LeftClick, si.Mouse_MiddleClick, si.Mouse_RightClick, "X1", "X2", si.Mapping_MouseGestureCustom };
                string[] mgWords =
                {
                    si.Mapping_MouseGestureLeft, si.Mapping_MouseGestureRight,
                    si.Mapping_MouseGestureUp, si.Mapping_MouseGestureDown,
                    si.Mapping_MouseGestureClick,
                };
                for (int b = 0; b < mgButtonNames.Length; b++)
                {
                    if ((mgs.GestureButtons & (1 << b)) == 0) continue;
                    for (int g = 0; g < mgWords.Length; g++)
                    {
                        list.Add(new InputChoice
                        {
                            Descriptor = "Mouse Gesture " + PadForge.Engine.Mouse.MouseGestureRecognizer.Keys[b][g],
                            DisplayName = string.Format(si.Mapping_MouseGesture_Format, mgButtonNames[b], mgWords[g]),
                        });
                    }
                }
            }

            return list.ToArray();
        }

        /// <summary>A device's inputs by the numbers it is read with: its
        /// object list, or the joystick's own numbers under Force Raw Joystick
        /// Mode.</summary>
        internal static DeviceObjectItem[] ObjectsOf(UserDevice ud)
            => RawModeObjects(ud) ?? ud?.DeviceObjects;

        /// <summary>The objects that name a device's inputs: its own
        /// (<see cref="ObjectsOf"/>), and without an object list those every
        /// gamepad, mouse or keyboard has. A record has no list before PadForge
        /// first opens the device, nor when a version before 2.4.0 saved it.
        /// Empty where the list counts and for no known device.</summary>
        internal static DeviceObjectItem[] NamesOf(UserDevice ud)
            => ObjectsOf(ud) is { Length: > 0 } own ? own
                : ud == null || UseRawNumberedNaming(ud) ? System.Array.Empty<DeviceObjectItem>() : ObjectsOfKind(ud.CapType);

        /// <summary>A device's axis by the name its input list gives it
        /// (<see cref="BuildInputChoices"/>), or null when it names none
        /// there.</summary>
        internal static string AxisName(UserDevice ud, int index)
        {
            if (ud == null) return null;
            if (UseRawNumberedNaming(ud)) return string.Format(Strings.Instance.DevObj_AxisN, index);
            foreach (var o in ud.DeviceObjects ?? System.Array.Empty<DeviceObjectItem>())
                if (o.IsAxis && !o.IsSlider && o.InputIndex == index && !string.IsNullOrEmpty(o.Name))
                    return LocalizeObjectName(o.Name);
            return null;
        }

        /// <summary>The name a device's input list gives an input
        /// (<see cref="BuildInputChoices"/>): its number where the list counts,
        /// and for no known device.</summary>
        internal static string InputName(UserDevice ud, string descriptor)
        {
            var objects = ud == null || UseRawNumberedNaming(ud) ? System.Array.Empty<DeviceObjectItem>() : NamesOf(ud);
            return ResolveDescriptorText(descriptor, objects) ?? ResolveRawNumberedText(descriptor);
        }

        // The ways a hat points, clockwise from the top.
        private static readonly string[] HatWays = { "Up", "UpRight", "Right", "DownRight", "Down", "DownLeft", "Left", "UpLeft" };

        /// <summary>The way a hat points as an input, "POV 0 UpRight", from the
        /// hundredths of a degree a device reports.</summary>
        internal static string HatDescriptor(int hat, int angle)
            => "POV " + hat + " " + HatWays[(System.Math.Max(angle, 0) % 36000 + 2250) / 4500 % 8];

        /// <summary>The inputs every gamepad, mouse or keyboard has, and none
        /// for another kind of device.</summary>
        private static DeviceObjectItem[] ObjectsOfKind(int capType)
        {
            return capType switch
            {
                InputDeviceType.Gamepad =>
                [
                    .. Enumerable.Range(0, 6).Select(i => Named(GamepadObjectNames.Axis(i), i, ObjectGuid.ZAxis, DeviceObjectTypeFlags.AbsoluteAxis)),
                    .. Enumerable.Range(0, 11).Select(i => Named(GamepadObjectNames.Button(i), i, ObjectGuid.Button, DeviceObjectTypeFlags.PushButton)),
                    Named("D-Pad", 0, ObjectGuid.PovController, DeviceObjectTypeFlags.PointOfViewController),
                ],
                InputDeviceType.Mouse => SdlMouseWrapper.MouseObjects(),
                InputDeviceType.Keyboard => SdlKeyboardWrapper.KeyObjects(Enumerable.Range(0, CustomInputState.MaxButtons).ToArray()),
                _ => System.Array.Empty<DeviceObjectItem>(),
            };

            static DeviceObjectItem Named(string name, int index, System.Guid type, DeviceObjectTypeFlags flags)
                => new() { InputIndex = index, ObjectTypeGuid = type, ObjectType = flags, Name = name };
        }

        /// <summary>
        /// Whether Force Raw Joystick Mode reads a device by other numbers than
        /// its object list has. That mode reads a joystick SDL opened as a
        /// gamepad by the joystick's numbers (SdlDeviceWrapper.GetJoystickState),
        /// and the object list names the gamepad's positions. A pad that is away
        /// answers from its record. A phone's pad, a linked PC's and a Bliss-Box
        /// port have one set of numbers, the list's.
        /// </summary>
        internal static bool ReadsJoystickNumbers(UserDevice ud)
        {
            if (ud?.ForceRawJoystickMode != true || !UseRawNumberedNaming(ud)) return false;
            return ud.Device is { } device
                ? device.GamepadHandle != System.IntPtr.Zero
                : ud.CapType == InputDeviceType.Gamepad && !string.IsNullOrEmpty(ud.SdlGuid)
                    && ud.DevicePath?.StartsWith("peer://", System.StringComparison.Ordinal) != true;
        }

        /// <summary>The inputs a pad has under Force Raw Joystick Mode, or null
        /// when its own object list holds (<see cref="ReadsJoystickNumbers"/>).
        /// The buttons are the ones the Devices page shows.</summary>
        internal static DeviceObjectItem[] RawModeObjects(UserDevice ud)
        {
            if (!ReadsJoystickNumbers(ud)) return null;
            var device = ud.Device;
            int axes = device != null ? System.Math.Min(UserDevice.RawModeAxisSpan(device), device.RawAxisCount)
                : ud.HasExtraGenericAxes ? ud.RawAxisCount : 6;
            axes = System.Math.Min(axes, CustomInputState.MaxAxis + CustomInputState.MaxSliders);

            var objects = new System.Collections.Generic.List<DeviceObjectItem>();
            // An axis from MaxAxis up is stored as a slider, by its place there.
            for (int i = 0; i < axes; i++)
                objects.Add(i < CustomInputState.MaxAxis
                    ? Named("Axis", i, ObjectGuid.ZAxis, DeviceObjectTypeFlags.AbsoluteAxis)
                    : Named("Slider", i - CustomInputState.MaxAxis, ObjectGuid.Slider, DeviceObjectTypeFlags.AbsoluteAxis));
            foreach (int i in PadForge.Services.InputService.ResolveButtonIndices(ud))
                objects.Add(Named("Button", i, ObjectGuid.Button, DeviceObjectTypeFlags.PushButton));
            for (int i = 0; i < ud.CapPovCount; i++)
                objects.Add(Named("POV", i, ObjectGuid.PovController, DeviceObjectTypeFlags.PointOfViewController));
            return objects.ToArray();

            static DeviceObjectItem Named(string kind, int index, System.Guid type, DeviceObjectTypeFlags flags)
                => new() { InputIndex = index, ObjectTypeGuid = type, ObjectType = flags, Name = kind + " " + index };
        }

        /// <summary>
        /// Returns true when the device should use raw numbered naming (Button 0, Axis 1, etc.)
        /// in the mapping list.
        /// </summary>
        internal static bool UseRawNumberedNaming(UserDevice ud) =>
            // A Bliss-Box port names its objects for the controller plugged
            // into it (#469), whatever joystick type SDL gives the port.
            !PadForge.Common.Input.BlissBoxRuntime.NamesObjects(ud) &&
            (ud.ForceRawJoystickMode ||
            (ud.CapType != InputDeviceType.Gamepad &&
             ud.CapType != InputDeviceType.Mouse &&
             ud.CapType != InputDeviceType.Keyboard &&
             // NFC readers carry one named button ("Any NFC Tag"). Show the
             // friendly name from GetDeviceObjects, not "Button 0" (#150).
             ud.CapType != InputDeviceType.Nfc &&
             // Consumer Control buttons are named from the canonical usage
             // table ("Play/Pause", "Voice Command"), not "Button 0" (#168).
             ud.CapType != InputDeviceType.ConsumerControl &&
             // Microphone rows' entire surface is named phrases ("Any
             // Phrase", the user's own names). Numbered labels would hide
             // every one of them (#317, the #150 shape again).
             ud.CapType != InputDeviceType.Microphone &&
             // Handheld hidden buttons are named by the user at learn time
             // (#343, the #150 shape once more).
             ud.CapType != InputDeviceType.HandheldButtons &&
             // Head tracker axes are named (Head Yaw, Head Pitch, ...),
             // not "Axis N" (#355).
             ud.CapType != InputDeviceType.HeadTracker &&
             // A VR controller's controls are named (Trigger, Thumbstick X,
             // Menu Button), not "Button 0" (#403).
             ud.CapType != InputDeviceType.VrController &&
             // G-keys carry the Logitech software's own names, and the
             // fallback still says which key in which mode (#454).
             ud.CapType != InputDeviceType.LogitechGKeys &&
             // The keyboard screen keys are named for the keys (#519).
             ud.CapType != InputDeviceType.KeyboardScreenKeys &&
             // A Falcon's handle axes and grip buttons are named (#521).
             ud.CapType != InputDeviceType.NovintFalcon &&
             // Telemetry axes and gears are named (Speed, Gear 3, #531).
             ud.CapType != InputDeviceType.GameTelemetry &&
             // Chat commands are named for their words (!jump, #555).
             ud.CapType != InputDeviceType.TwitchChat &&
             // A program names every control it declares (#600).
             ud.CapType != InputDeviceType.Program &&
             // Analog keys are named for their legends (#468).
             ud.CapType != InputDeviceType.AnalogKeyboard &&
             ud.CapType != InputDeviceType.Tablet));

        /// <summary>Surfaces touchpad gesture descriptors in the input
        /// picker, one block per touchpad surface the device exposes.
        /// Finger-count gating: 2-finger gestures only on pads with
        /// ≥2 fingers, 3-finger only on ≥3, etc. Shape gestures
        /// (Circle / Square / ...) are always available since they're
        /// single-finger. Custom user-recorded gestures intentionally
        /// don't surface here. They appear in the picker only after
        /// the user records them through the Touchpad group, gated by
        /// the per-gesture DeviceClass / TouchpadIndex filter.</summary>
        private static void AddTouchpadGestureChoices(
            System.Collections.Generic.List<InputChoice> list,
            UserDevice ud,
            Strings si,
            System.Func<int, PadForge.Engine.Touchpad.TouchpadGestureSettings> settingsForPad = null)
        {
            // Best-effort pad / finger counts. Live device snapshot
            // gives the authoritative numbers. Absent that, fall back
            // per device type. PTP system touchpads (ud.IsTouchpad with
            // ud.Device == null, because data flows through PrecisionTouchpadReader
            // rather than an ISdlInputDevice wrapper) always support
            // PtpMaxFingers (5) per the HID PTP spec, so the fallback
            // must reflect that or 3/4/5-finger gestures never surface
            // in the picker.
            // Persisted CapTouchpadCount keeps both pads' gesture descriptors
            // available when the device is offline (no live wrapper). The live
            // snapshot overrides with authoritative pad + finger counts.
            int numPads = ud.CapTouchpadCount > 0 ? ud.CapTouchpadCount : 1;
            int fallbackFingers = ud.IsTouchpad
                ? PadForge.Engine.PrecisionTouchpadReader.PtpMaxFingers
                : 2;
            int[] perPadFingers = new int[numPads];
            for (int i = 0; i < numPads; i++)
                // Persisted per-pad counts first, the raw picker's rule. This
                // block went straight to the per-type constant and threw the
                // saved answer away, so an offline single-finger pad still
                // offered two-finger gestures it cannot produce. The constant
                // stays the fallback for configs that predate the field, which
                // is where the system touchpad's own maximum belongs: it has no
                // wrapper, so it never fills the array.
                perPadFingers[i] = (ud.CapTouchpadFingerCounts != null
                                    && i < ud.CapTouchpadFingerCounts.Length)
                    ? ud.CapTouchpadFingerCounts[i]
                    : fallbackFingers;
            {
                var state = ud.InputState;
                if (state?.Touchpads != null && state.Touchpads.Length > 0)
                {
                    numPads = state.Touchpads.Length;
                    perPadFingers = new int[numPads];
                    for (int p = 0; p < numPads; p++)
                        perPadFingers[p] = state.Touchpads[p]?.MaxFingers ?? 0;
                }
            }

            // Multi-pad devices (Steam Controller 2026 / Steam Deck /
            // original Steam Controller) need a per-pad disambiguator
            // in the display name so the picker doesn't show two
            // identical "Swipe Up" entries the user can't tell apart.
            // Single-pad devices (DualSense / DS4 / etc.) skip the
            // wrapping so the labels stay terse.
            bool multiPad = numPads > 1;

            for (int p = 0; p < numPads; p++)
            {
                int max = perPadFingers[p];
                string PadWrap(string label) => multiPad
                    ? string.Format(si.Mapping_TouchpadGesture_PadPrefix_Format, p + 1, label)
                    : label;

                // Gating. When the App layer passes a per-pad settings
                // provider, surface only the gesture categories the
                // user has enabled. Disabled pads contribute nothing.
                // "InBoxOnly" suppresses custom (custom is surfaced by
                // a different code path in InputService). Each category
                // toggle hides its descriptors when off. Provider==null
                // defaults to "show everything" so callers without
                // profile context (legacy / future device-only picker)
                // still get a functional list.
                var s = settingsForPad?.Invoke(p);

                // Stick / D-pad output is independent of the gesture
                // master toggle and the In-box / Custom mode picker.
                // It's a separate channel the user opts into via its
                // own EnableJoystickOutput. Surface its descriptors
                // first so a user who only wants stick/D-pad output (and
                // has gestures fully disabled) still sees these in the
                // picker.
                //
                // Display names ALWAYS include the word "Touchpad" so
                // the user can tell these apart from a gamepad's own
                // physical sticks and D-pad. Picking "Stick X" out of
                // a flat list when your DualSense is also on the slot
                // would be ambiguous otherwise. For single-pad devices
                // the wrap is plain "Touchpad Stick X". Multi-pad uses
                // the pad-prefix format "Touchpad 1: Stick X" (1-based,
                // matching the per-finger axes and Devices previews).
                if (s?.EnableJoystickOutput == true)
                {
                    string StickWrap(string label) => multiPad
                        ? string.Format(si.Mapping_TouchpadGesture_PadPrefix_Format, p + 1, label)
                        : string.Format(si.Mapping_TouchpadGesture_SinglePadNoun_Format, label);
                    AddGesture(list, p, "StickX", StickWrap(si.Mapping_TouchpadGesture_StickX));
                    AddGesture(list, p, "StickY", StickWrap(si.Mapping_TouchpadGesture_StickY));
                    string dpadMode = s.JoystickDPadMode ?? "FourWay";
                    if (!string.Equals(dpadMode, "Off", System.StringComparison.OrdinalIgnoreCase))
                    {
                        AddGesture(list, p, "DPadUp",    StickWrap(si.Mapping_TouchpadGesture_DPadUp));
                        AddGesture(list, p, "DPadRight", StickWrap(si.Mapping_TouchpadGesture_DPadRight));
                        AddGesture(list, p, "DPadDown",  StickWrap(si.Mapping_TouchpadGesture_DPadDown));
                        AddGesture(list, p, "DPadLeft",  StickWrap(si.Mapping_TouchpadGesture_DPadLeft));
                    }
                }

                if (s != null && !s.Enabled) continue;
                bool showInBox = s == null
                    || string.Equals(s.Mode, "Both", System.StringComparison.OrdinalIgnoreCase)
                    || string.Equals(s.Mode, "InBoxOnly", System.StringComparison.OrdinalIgnoreCase);
                if (!showInBox) continue;
                bool gateSpots     = s?.EnableTouchSpots           ?? true;
                bool gate4Way      = s?.EnableFourWaySwipes        ?? true;
                bool gate8Way      = s?.EnableEightWaySwipes       ?? true;
                bool gateRadial    = s?.EnableRadialZones          ?? true;
                int  radialCount   = s?.RadialZoneCount             ?? 8;
                // ─────────────────────────────────────────────────────────
                //  These MIRROR GestureRecognizer's gating contract, which is
                //  written out in full there. The short form: a family is
                //  offered when the master switch is on, the in-box lane is
                //  allowed, and THAT FAMILY'S OWN checkbox is ticked. Never
                //  gate one family on another family's checkbox.
                //
                //  A finger-count test (max >= 2, max >= 3) is hardware
                //  capability and is fine. gateTaps and gateTwoSwipe legitimately
                //  appear under the max >= 2 block because the one- and
                //  two-finger taps/swipes ARE those families.
                //
                //  This list is a flat row of peer checkboxes on screen. If a
                //  gate here stops matching the recognizer, the user sees an
                //  empty dropdown with no explanation, which is exactly the bug
                //  that made this comment necessary.
                // ─────────────────────────────────────────────────────────
                bool gateTaps      = s?.EnableTaps                 ?? true;
                bool gateLongPress = s?.EnableLongPress            ?? true;
                bool gateTwoSwipe  = s?.EnableTwoFingerSwipes      ?? true;
                bool gatePinch     = s?.EnablePinchSpread          ?? true;
                bool gateRotate    = s?.EnableRotate               ?? true;
                bool gateThree     = s?.EnableThreeFingerGestures  ?? true;
                bool gateFour      = s?.EnableFourFingerGestures   ?? true;
                bool gateFive      = s?.EnableFiveFingerGestures   ?? true;
                bool gateShape     = s?.EnableShapeGestures        ?? true;

                // Touch spots (#178): held-while-touched zone buttons.
                // TouchMulti needs a pad that can report 2+ fingers.
                if (gateSpots)
                {
                    AddGesture(list, p, "TouchLeft",  PadWrap(si.Mapping_TouchpadGesture_TouchLeft));
                    AddGesture(list, p, "TouchRight", PadWrap(si.Mapping_TouchpadGesture_TouchRight));
                    AddGesture(list, p, "TouchTop",   PadWrap(si.Mapping_TouchpadGesture_TouchTop));
                    if (max >= 2)
                        AddGesture(list, p, "TouchMulti", PadWrap(si.Mapping_TouchpadGesture_TouchMulti));
                }

                // Single-finger 4-way swipes
                if (gate4Way)
                {
                    AddGesture(list, p, "SwipeUp",    PadWrap(si.Mapping_TouchpadGesture_SwipeUp));
                    AddGesture(list, p, "SwipeDown",  PadWrap(si.Mapping_TouchpadGesture_SwipeDown));
                    AddGesture(list, p, "SwipeLeft",  PadWrap(si.Mapping_TouchpadGesture_SwipeLeft));
                    AddGesture(list, p, "SwipeRight", PadWrap(si.Mapping_TouchpadGesture_SwipeRight));
                }
                // 8-way diagonals layer on top of 4-way axial
                if (gate8Way)
                {
                    AddGesture(list, p, "SwipeNE", PadWrap(si.Mapping_TouchpadGesture_SwipeNE));
                    AddGesture(list, p, "SwipeNW", PadWrap(si.Mapping_TouchpadGesture_SwipeNW));
                    AddGesture(list, p, "SwipeSE", PadWrap(si.Mapping_TouchpadGesture_SwipeSE));
                    AddGesture(list, p, "SwipeSW", PadWrap(si.Mapping_TouchpadGesture_SwipeSW));
                }
                if (gateTaps)
                {
                    AddGesture(list, p, "Tap",       PadWrap(si.Mapping_TouchpadGesture_Tap));
                    AddGesture(list, p, "DoubleTap", PadWrap(si.Mapping_TouchpadGesture_DoubleTap));
                    AddGesture(list, p, "TripleTap", PadWrap(si.Mapping_TouchpadGesture_TripleTap));
                }
                if (gateLongPress)
                    AddGesture(list, p, "LongPress", PadWrap(si.Mapping_TouchpadGesture_LongPress));
                // Radial zones. Only the currently-active count
                // appears in the picker (matching the recipe semantics:
                // "Settings_side toggle gates which count fires").
                // Append the degree-from-top angle so the user can tell
                // which direction a zone covers without counting wedges.
                // Engine math anchors zone 0 to 0° (top) and increases
                // clockwise: 90° = right, 180° = down, 270° = left.
                if (gateRadial)
                {
                    int zc = radialCount;
                    for (int z = 0; z < zc; z++)
                        list.Add(new InputChoice
                        {
                            Descriptor = $"Touchpad {p} RadialZone{zc}_{z}",
                            DisplayName = PadWrap(string.Format(
                                si.Mapping_TouchpadGesture_RadialZone_Format, zc, z)
                                + " (" + RadialZoneAngleLabel(zc, z) + ")"),
                        });
                }
                // Single-finger shapes
                if (gateShape)
                    foreach (var name in Engine.Touchpad.InBoxShapeTemplates.Names)
                        AddGesture(list, p, name, PadWrap(ResolveShapeName(si, name)));

                if (max >= 2)
                {
                    if (gateTwoSwipe)
                    {
                        AddGesture(list, p, "TwoFingerSwipeUp",    PadWrap(si.Mapping_TouchpadGesture_TwoFingerSwipeUp));
                        AddGesture(list, p, "TwoFingerSwipeDown",  PadWrap(si.Mapping_TouchpadGesture_TwoFingerSwipeDown));
                        AddGesture(list, p, "TwoFingerSwipeLeft",  PadWrap(si.Mapping_TouchpadGesture_TwoFingerSwipeLeft));
                        AddGesture(list, p, "TwoFingerSwipeRight", PadWrap(si.Mapping_TouchpadGesture_TwoFingerSwipeRight));
                    }
                    if (gateTaps)
                        AddGesture(list, p, "TwoFingerTap", PadWrap(si.Mapping_TouchpadGesture_TwoFingerTap));
                    if (gatePinch)
                    {
                        AddGesture(list, p, "Pinch",     PadWrap(si.Mapping_TouchpadGesture_Pinch));
                        AddGesture(list, p, "Spread",    PadWrap(si.Mapping_TouchpadGesture_Spread));
                        AddGesture(list, p, "PinchAxis", PadWrap(si.Mapping_TouchpadGesture_PinchAxis));
                    }
                    if (gateRotate)
                    {
                        AddGesture(list, p, "RotateCW",   PadWrap(si.Mapping_TouchpadGesture_RotateCW));
                        AddGesture(list, p, "RotateCCW",  PadWrap(si.Mapping_TouchpadGesture_RotateCCW));
                        AddGesture(list, p, "RotateAxis", PadWrap(si.Mapping_TouchpadGesture_RotateAxis));
                    }
                }
                if (max >= 3 && gateThree)
                {
                    // The finger-count toggle is the WHOLE opt-in for this
                    // family, matching the recognizer. Both arms used to also
                    // require the one- and two-finger families' switches
                    // (EnableTwoFingerSwipes for the swipes, EnableTaps for the
                    // tap), so turning on "Three-Finger Gestures" listed nothing
                    // at all and read as broken.
                    AddGesture(list, p, "ThreeFingerSwipeUp",    PadWrap(si.Mapping_TouchpadGesture_ThreeFingerSwipeUp));
                    AddGesture(list, p, "ThreeFingerSwipeDown",  PadWrap(si.Mapping_TouchpadGesture_ThreeFingerSwipeDown));
                    AddGesture(list, p, "ThreeFingerSwipeLeft",  PadWrap(si.Mapping_TouchpadGesture_ThreeFingerSwipeLeft));
                    AddGesture(list, p, "ThreeFingerSwipeRight", PadWrap(si.Mapping_TouchpadGesture_ThreeFingerSwipeRight));
                    AddGesture(list, p, "ThreeFingerTap",        PadWrap(si.Mapping_TouchpadGesture_ThreeFingerTap));
                }
                if (max >= 4 && gateFour)
                {
                    // Same as the three-finger family above: the count toggle
                    // is the whole opt-in.
                    AddGesture(list, p, "FourFingerSwipeUp",    PadWrap(si.Mapping_TouchpadGesture_FourFingerSwipeUp));
                    AddGesture(list, p, "FourFingerSwipeDown",  PadWrap(si.Mapping_TouchpadGesture_FourFingerSwipeDown));
                    AddGesture(list, p, "FourFingerSwipeLeft",  PadWrap(si.Mapping_TouchpadGesture_FourFingerSwipeLeft));
                    AddGesture(list, p, "FourFingerSwipeRight", PadWrap(si.Mapping_TouchpadGesture_FourFingerSwipeRight));
                    AddGesture(list, p, "FourFingerTap",        PadWrap(si.Mapping_TouchpadGesture_FourFingerTap));
                }
                // Tap-only family, so the count toggle is the whole condition.
                if (max >= 5 && gateFive)
                {
                    AddGesture(list, p, "FiveFingerTap", PadWrap(si.Mapping_TouchpadGesture_FiveFingerTap));
                }
            }
        }

        private static void AddGesture(System.Collections.Generic.List<InputChoice> list,
            int padIdx, string name, string display)
        {
            list.Add(new InputChoice
            {
                Descriptor = $"Touchpad {padIdx} {name}",
                DisplayName = string.IsNullOrEmpty(display) ? name : display,
            });
            // Half-qualified twins, pad 0 only, the same rule the windowed
            // finger sources follow: the halves model Steam's split of a
            // SINGLE physical pad, and a multi-pad device has a real pad per
            // half. A gesture fires under both its whole-pad name and the half
            // it started on, so both are bindable.
            if (padIdx != 0 || !IsHalfQualifiableGesture(name)) return;
            foreach (string half in new[] { "Left", "Right" })
            {
                list.Add(new InputChoice
                {
                    Descriptor = $"Touchpad {padIdx} {name} {half}",
                    DisplayName = (string.IsNullOrEmpty(display) ? name : display)
                        + " (" + TouchpadWindowPhrase(half) + ")",
                });
            }
        }

        /// <summary>The gesture families the recognizer qualifies by half:
        /// single-finger taps and swipes. Multi-finger families are not
        /// qualified, so advertising halves for them would offer sources
        /// nothing ever fires.</summary>
        private static bool IsHalfQualifiableGesture(string name)
            => name == "Tap" || name == "DoubleTap" || name == "TripleTap"
               || (name.StartsWith("Swipe", System.StringComparison.Ordinal)
                   && name.Length > "Swipe".Length);

        /// <summary>Resolves a bare touchpad gesture name (the descriptor
        /// with "Touchpad {pad} " stripped) to its localized label. Used
        /// by the reverse descriptor path (mapping-row neg sources, the
        /// macro trigger chip) so gesture descriptors stop rendering as
        /// raw internal names. In-box names look up their
        /// Mapping_TouchpadGesture_* key. Custom gestures show their
        /// user-given name. Radial zones reuse the picker's count/index
        /// + angle format. Returns null for names that resolve to no
        /// known gesture so callers can fall back to raw text.</summary>
        internal static string ResolveTouchpadGestureLabel(Strings si, string gestureName)
        {
            if (string.IsNullOrEmpty(gestureName)) return null;
            if (gestureName.StartsWith("Custom_", System.StringComparison.Ordinal))
                return gestureName.Substring("Custom_".Length);
            if (gestureName.StartsWith("RadialZone", System.StringComparison.Ordinal))
            {
                var rz = gestureName.Substring("RadialZone".Length).Split('_');
                if (rz.Length == 2 && int.TryParse(rz[0], out int zc) && int.TryParse(rz[1], out int z))
                    return string.Format(si.Mapping_TouchpadGesture_RadialZone_Format, zc, z)
                        + " (" + RadialZoneAngleLabel(zc, z) + ")";
                return null;
            }
            // Half-qualified single-finger names ("SwipeUp Left") resolve to
            // their base label with the half phrase appended, the shape every
            // other windowed source already renders.
            foreach (string half in new[] { "Left", "Right" })
            {
                if (!gestureName.EndsWith(" " + half, System.StringComparison.Ordinal)) continue;
                string bare = gestureName.Substring(0, gestureName.Length - half.Length - 1);
                if (!IsHalfQualifiableGesture(bare)) break;
                string baseLabel = ResolveTouchpadGestureLabel(si, bare);
                return baseLabel == null ? null : baseLabel + " (" + TouchpadWindowPhrase(half) + ")";
            }

            // Single-token in-box names map 1:1 onto their string keys
            // (TouchLeft, SwipeUp, Pinch, StickX, DPadUp, Circle, ...).
            // Strings.Get returns the key itself when no resource
            // exists, which doubles as the unknown-name signal.
            if (gestureName.IndexOf(' ') >= 0) return null;
            string key = "Mapping_TouchpadGesture_" + gestureName;
            string label = Strings.Get(key);
            return string.Equals(label, key, System.StringComparison.Ordinal) ? null : label;
        }

        private static string ResolveShapeName(Strings si, string shape) => shape switch
        {
            "Circle"     => si.Mapping_TouchpadGesture_Circle,
            "CircleCCW"  => si.Mapping_TouchpadGesture_CircleCCW,
            "Square"     => si.Mapping_TouchpadGesture_Square,
            "Triangle"   => si.Mapping_TouchpadGesture_Triangle,
            "Z"          => si.Mapping_TouchpadGesture_Z,
            "Checkmark"  => si.Mapping_TouchpadGesture_Checkmark,
            _            => shape,
        };

        /// <summary>Returns the radial-zone direction as a degree-from-top
        /// label ("0°" = up, "90°" = right, "180°" = down, "270°" = left).
        /// Matches the engine math: zone 0 anchors at 0° (top), zones
        /// increase clockwise in 360/N steps. Degrees-from-top is the
        /// most culture-neutral notation for compass-style directions.
        /// The analog-clock convention (e.g. "3 o'clock" = right)
        /// doesn't read the same everywhere, but mathematics degrees do.</summary>
        private static string RadialZoneAngleLabel(int zoneCount, int zoneIdx)
        {
            if (zoneCount <= 0) return zoneIdx.ToString();
            int degrees = (360 * zoneIdx) / zoneCount;
            return degrees.ToString() + "°";
        }
    }
}
