using System;
using System.Buffers.Binary;

namespace PadForge.Engine.RemoteLink
{
    /// <summary>
    /// Compact wire codec for <see cref="CustomInputState"/> — the payload the
    /// Remote Link transport seals into each datagram (issue #138).
    ///
    /// Every frame is absolute (full state, not a delta): the decoder resets to a
    /// neutral baseline and applies only the blocks the frame carries, so any
    /// single frame fully reconstructs the state with no dependence on the
    /// previous one. That is what makes newest-wins datagram loss self-healing —
    /// a dropped frame is simply superseded.
    ///
    /// Compactness without giving up absoluteness: a present-block bitmask omits
    /// whole blocks, and within the analog blocks each element is sent only when
    /// it differs from its neutral value (stick center, trigger zero, POV
    /// centered). A centered gamepad with nothing pressed encodes to 3 bytes.
    ///
    /// Encoder and decoder share <see cref="AxisNeutral"/>; that definition only
    /// affects how compact an idle device is, never correctness — an omitted
    /// element always decodes back to exactly the neutral the encoder skipped.
    /// </summary>
    public static class CustomInputStateCodec
    {
        /// <summary>Codec format version. Bump only on an incompatible layout change.</summary>
        public const byte Version = 1;

        [Flags]
        private enum Block : ushort
        {
            None = 0,
            Axis = 1 << 0,
            Sliders = 1 << 1,
            Povs = 1 << 2,
            Buttons = 1 << 3,
            Gyro = 1 << 4,
            Accel = 1 << 5,
            Battery = 1 << 6,
            Touchpad = 1 << 7,
            Midi = 1 << 8,
            // Post-3.5.0 state families (issues #146/#151/#154). Appended
            // AFTER every older block in the frame, which keeps mixed
            // versions compatible without a Version bump: an old decoder
            // reads its known blocks in order, never reaches these, and
            // its final `o <= payload.Length` check tolerates the tail.
            Ir = 1 << 9,
            JoyConIr = 1 << 10,
            JoyCon2Mouse = 1 << 11,
            // Aux (left-side) accelerometer, issue #199: Nunchuk / left Joy-Con.
            AccelAux = 1 << 12,
            // Unclamped Raw Input mouse counts, issue #200. Appended after
            // AccelAux under the same mixed-version tail rule.
            MouseRaw = 1 << 13,
            // Capsense touch channels (stick tops / grips, fork API).
            // Appended after MouseRaw under the same mixed-version tail rule.
            CapSense = 1 << 14,
            // NFC tag buttons (Switch right Joy-Con / Pro reader, issue #241).
            // Appended after CapSense under the same mixed-version tail rule.
            // Variable-length: a span byte then ceil(span/8) bitmask bytes.
            // Button 0 = "Any NFC Tag" is registry-independent and always
            // meaningful remotely; per-tag buttons resolve against the
            // consumer's own NfcTagRegistry, the shared-config assumption
            // every remote binding already makes.
            Nfc = 1 << 15,
            // BIT 15 EXHAUSTS THIS MASK. Every further block rides the
            // magic-guarded extension tail below, never a widened mask:
            // widening would move the payload start and break every peer.
        }

        /// <summary>Guards the extension tail. The presence mask above is a
        /// FULL u16, so post-Nfc blocks live in a second section appended
        /// after every v1 block: this magic byte, then a u16 ext mask, then
        /// the ext payloads in <see cref="BlockExt"/> order. Old decoders
        /// stop after their known blocks and their trailing
        /// <c>o &lt;= payload.Length</c> check tolerates the tail, which is
        /// the same compatibility rule the post-3.5.0 blocks already rely
        /// on. Same shape as the DeviceList v2/v3 tails.</summary>
        private const byte ExtMagic = 0xE6;

        [Flags]
        private enum BlockExt : ushort
        {
            None = 0,
            /// <summary>Aux (left-side) gyroscope, issue #252: the left
            /// Joy-Con of a combined pair. Capability-gated like Gyro /
            /// Accel / AccelAux, because a zeroed array is a legitimate
            /// reading (a still controller), not "absent".</summary>
            GyroAux = 1 << 0,
            /// <summary>Ring-Con flex (hifihedgehog/SDL#33 Part 13), one
            /// float. Presence inferred from the state like JoyConIr: 0 is
            /// rest or no Ring-Con, the neutral an omitted block decodes
            /// to. Written after GyroAux, so a decoder that knows only
            /// GyroAux reads its block and leaves this one in the tail.</summary>
            RingCon = 1 << 1,
            /// <summary>Analog keyboard key depths (issue #468): a count
            /// byte, then a u16 key code and a u16 depth (0..65535) per key
            /// that is down. Presence inferred from the state: no key down
            /// omits the block, and an omitted block decodes to no key down,
            /// the neutral the encoder skipped. Written after RingCon under
            /// the same tail rule.</summary>
            AnalogKeys = 1 << 2,
            /// <summary>The IR aim went through a light-gun window, a Wii
            /// Remote's calibration (#485) or a GunCon 2's beam window, so the
            /// receiving read adds no Pointer group bar offset. The bit alone
            /// carries it, with no payload, and it means nothing without the
            /// Ir block.</summary>
            IrCalibrated = 1 << 3,
            /// <summary>A mouse's wheels in Windows' wheel units, two int32
            /// (#600): Wheel Travel reads them. Presence inferred from the
            /// state: both 0 omits the block, the neutral it decodes to.</summary>
            MouseWheel = 1 << 4,
            /// <summary>Button 16 is a button of the device's own and its
            /// first pad's click rides the pad alone (#600,
            /// CustomInputState.OwnButtonSixteen): a program's device that
            /// declared both. The bit alone carries it, with no payload, and
            /// a frame without it reads as every other device's.</summary>
            OwnButtonSixteen = 1 << 5,
            /// <summary>How far each relative axis of a controller has gone
            /// (#600, CustomInputState.RelativeTotals): a u32 mask of the
            /// axes that have a total, then an int64 each. Presence inferred
            /// from the state: no total omits the block, and an omitted block
            /// decodes to none. Written after MouseWheel under the same tail
            /// rule.</summary>
            RelativeTotals = 1 << 6,
        }

        /// <summary>Capsense channels carried on the wire (one byte,
        /// one bit per channel). Encode and decode BOTH size from this.</summary>
        private const int CapSenseWireSlots = 4;

        /// <summary>The axes and sliders a running total can be of, one bit
        /// each in the block's mask.</summary>
        private const int RelativeTotalSlots = CustomInputState.MaxAxis + CustomInputState.MaxSliders;

        /// <summary>
        /// Which optional sensor blocks the device exposes. Gyro and accel arrays
        /// are always allocated on <see cref="CustomInputState"/> and zeroed when
        /// absent, so their presence cannot be inferred from the state — the
        /// negotiated capability says whether to send them. Touchpad, MIDI, and
        /// battery presence are inferred from the state directly.
        /// </summary>
        public readonly struct Caps
        {
            public Caps(bool gyro, bool accel, bool accelAux = false, bool gyroAux = false)
            { Gyro = gyro; Accel = accel; AccelAux = accelAux; GyroAux = gyroAux; }
            public bool Gyro { get; }
            public bool Accel { get; }
            /// <summary>Aux (left-side) accelerometer: Nunchuk / left Joy-Con (#199).</summary>
            public bool AccelAux { get; }
            /// <summary>Aux (left-side) gyroscope: left Joy-Con of a pair (#252).</summary>
            public bool GyroAux { get; }
        }

        /// <summary>Neutral (idle) value for axis index <paramref name="i"/>:
        /// 32768 for the four stick axes (LX/LY/RX/RY), 0 for triggers and extras.</summary>
        public static int AxisNeutral(int i) => (i == 0 || i == 1 || i == 3 || i == 4) ? 32768 : 0;

        // ── Encode ──────────────────────────────────────────────────────────

        /// <summary>Encode into <paramref name="destination"/>, returning the byte count.
        /// Throws if the buffer is smaller than <see cref="MaxEncodedSize"/> for the state.</summary>
        public static int Encode(CustomInputState state, Caps caps, Span<byte> destination)
        {
            if (state == null) throw new ArgumentNullException(nameof(state));

            int o = 0;
            destination[o++] = Version;
            int presenceAt = o;
            o += 2; // presence u16 backfilled at the end

            Block present = Block.None;

            // Axis: 24-bit sub-mask + u16 per non-neutral axis.
            {
                Span<byte> mask = stackalloc byte[3];
                int count = 0;
                for (int i = 0; i < CustomInputState.MaxAxis; i++)
                    if (state.Axis[i] != AxisNeutral(i)) { mask[i >> 3] |= (byte)(1 << (i & 7)); count++; }
                if (count > 0)
                {
                    present |= Block.Axis;
                    mask.CopyTo(destination.Slice(o, 3)); o += 3;
                    for (int i = 0; i < CustomInputState.MaxAxis; i++)
                        if (state.Axis[i] != AxisNeutral(i)) o += WriteU16(destination, o, state.Axis[i]);
                }
            }

            // Sliders: 8-bit sub-mask + u16 per non-zero slider.
            {
                byte mask = 0; int count = 0;
                for (int i = 0; i < CustomInputState.MaxSliders; i++)
                    if (state.Sliders[i] != 0) { mask |= (byte)(1 << i); count++; }
                if (count > 0)
                {
                    present |= Block.Sliders;
                    destination[o++] = mask;
                    for (int i = 0; i < CustomInputState.MaxSliders; i++)
                        if (state.Sliders[i] != 0) o += WriteU16(destination, o, state.Sliders[i]);
                }
            }

            // POVs: 4-bit sub-mask + u16 per non-centered hat (centered = -1 is the neutral).
            {
                byte mask = 0; int count = 0;
                for (int i = 0; i < CustomInputState.MaxPovs; i++)
                    if (state.Povs[i] != -1) { mask |= (byte)(1 << i); count++; }
                if (count > 0)
                {
                    present |= Block.Povs;
                    destination[o++] = mask;
                    for (int i = 0; i < CustomInputState.MaxPovs; i++)
                        if (state.Povs[i] != -1) o += WriteU16(destination, o, state.Povs[i]);
                }
            }

            // Buttons: length-prefixed LSB-first bitmask, trimmed to the highest set bit.
            {
                int highest = -1;
                for (int i = 0; i < CustomInputState.MaxButtons; i++) if (state.Buttons[i]) highest = i;
                if (highest >= 0)
                {
                    present |= Block.Buttons;
                    int maskLen = (highest >> 3) + 1;
                    destination[o++] = (byte)maskLen;
                    var bytes = destination.Slice(o, maskLen);
                    bytes.Clear();
                    for (int i = 0; i <= highest; i++)
                        if (state.Buttons[i]) bytes[i >> 3] |= (byte)(1 << (i & 7));
                    o += maskLen;
                }
            }

            if (caps.Gyro)
            {
                present |= Block.Gyro;
                for (int i = 0; i < 3; i++) { BinaryPrimitives.WriteSingleLittleEndian(destination.Slice(o, 4), state.Gyro[i]); o += 4; }
            }

            if (caps.Accel)
            {
                present |= Block.Accel;
                for (int i = 0; i < 3; i++) { BinaryPrimitives.WriteSingleLittleEndian(destination.Slice(o, 4), state.Accel[i]); o += 4; }
            }

            // Charging alone is enough to send the block: a pad that reports
            // "charging, percent unknown" must not lose the flag on the wire.
            if (state.BatteryPercent >= 0 || state.BatteryCharging)
            {
                present |= Block.Battery;
                destination[o++] = (byte)(sbyte)Math.Clamp(state.BatteryPercent, -1, 100);
                destination[o++] = (byte)(state.BatteryCharging ? 1 : 0);
            }

            if (state.Touchpads != null && state.Touchpads.Length > 0)
            {
                present |= Block.Touchpad;
                destination[o++] = (byte)Math.Min(state.Touchpads.Length, 255);
                int padCount = Math.Min(state.Touchpads.Length, 255);
                for (int p = 0; p < padCount; p++)
                {
                    var pad = state.Touchpads[p];
                    // Clamp once and reuse for both the header byte and the loop
                    // bound, mirroring the pad-count path above, so decode (which
                    // reads the header byte) consumes exactly what encode wrote.
                    int fingers = Math.Min(pad?.MaxFingers ?? 0, 255);
                    destination[o++] = (byte)fingers;
                    destination[o++] = (byte)((pad != null && pad.Clicked) ? 1 : 0);
                    for (int f = 0; f < fingers; f++)
                    {
                        destination[o++] = (byte)(pad.FingerDown[f] ? 1 : 0);
                        BinaryPrimitives.WriteInt16LittleEndian(destination.Slice(o, 2), (short)Math.Clamp(pad.FingerContactId[f], short.MinValue, short.MaxValue)); o += 2;
                        o += WriteU16(destination, o, NormToU16(pad.FingerX[f]));
                        o += WriteU16(destination, o, NormToU16(pad.FingerY[f]));
                        o += WriteU16(destination, o, NormToU16(pad.FingerPressure[f]));
                    }
                }
            }

            if (state.Midi != null)
            {
                present |= Block.Midi;
                var midi = state.Midi;
                o += WriteBitmask128(destination, o, midi.Notes);
                o += WriteBitmask128(destination, o, midi.CcUp);
                o += WriteBitmask128(destination, o, midi.CcDown);
                int ccAt = o++; int ccCount = 0;
                for (int i = 0; i < MidiInputState.CcCount; i++)
                    if (midi.Cc[i] != 0) { destination[o++] = (byte)i; destination[o++] = midi.Cc[i]; ccCount++; }
                destination[ccAt] = (byte)ccCount;
                o += WriteU16(destination, o, midi.PitchBend);
            }

            // New blocks stay strictly after every pre-#146 block (see the
            // Block enum note on mixed-version compatibility).

            // Wii IR pointer (#146): sent only while a dot is detected; an
            // omitted block decodes to the neutral "no IR this frame".
            if (state.Ir.Detected)
            {
                present |= Block.Ir;
                BinaryPrimitives.WriteSingleLittleEndian(destination.Slice(o, 4), state.Ir.X); o += 4;
                BinaryPrimitives.WriteSingleLittleEndian(destination.Slice(o, 4), state.Ir.Y); o += 4;
            }

            // Joy-Con NIR intensity (#151): 0 means camera off / absent.
            if (state.JoyConIrIntensity != 0f)
            {
                present |= Block.JoyConIr;
                BinaryPrimitives.WriteSingleLittleEndian(destination.Slice(o, 4), state.JoyConIrIntensity); o += 4;
            }

            // Joy-Con 2 mouse deltas (#154): per-poll counts, 0 when idle.
            if (state.JoyCon2MouseDX != 0f || state.JoyCon2MouseDY != 0f)
            {
                present |= Block.JoyCon2Mouse;
                BinaryPrimitives.WriteSingleLittleEndian(destination.Slice(o, 4), state.JoyCon2MouseDX); o += 4;
                BinaryPrimitives.WriteSingleLittleEndian(destination.Slice(o, 4), state.JoyCon2MouseDY); o += 4;
            }

            // Aux (left-side) accelerometer (#199): Nunchuk / left Joy-Con.
            // Capability-gated like Gyro/Accel (a zeroed array is not "absent").
            if (caps.AccelAux)
            {
                present |= Block.AccelAux;
                for (int i = 0; i < 3; i++) { BinaryPrimitives.WriteSingleLittleEndian(destination.Slice(o, 4), state.AccelAux[i]); o += 4; }
            }

            // Unclamped mouse counts (#200): per-poll deltas, 0 when idle.
            if (state.MouseRawDX != 0 || state.MouseRawDY != 0)
            {
                present |= Block.MouseRaw;
                BinaryPrimitives.WriteInt32LittleEndian(destination.Slice(o, 4), state.MouseRawDX); o += 4;
                BinaryPrimitives.WriteInt32LittleEndian(destination.Slice(o, 4), state.MouseRawDY); o += 4;
            }

            // Capsense channels: presence inferred from the state (an
            // all-untouched frame omits the block, and an omitted block
            // decodes back to "nothing touched", exactly the neutral the
            // encoder skipped, per the header contract). One bit per
            // SDL_GAMEPAD_CAPSENSE_* channel, low bit = channel 0.
            if (state.CapSense != null)
            {
                // Width must match the decoder's slot count below: the
                // byte carries CapSenseWireSlots channels, and a fork that
                // grows SDL_GAMEPAD_CAPSENSE_COUNT must bump BOTH through
                // the one constant or the extra channels ship encoded and
                // get silently dropped on decode.
                byte touched = 0;
                int n = Math.Min(state.CapSense.Length, CapSenseWireSlots);
                for (int i = 0; i < n; i++) if (state.CapSense[i]) touched |= (byte)(1 << i);
                if (touched != 0)
                {
                    present |= Block.CapSense;
                    destination[o++] = touched;
                }
            }

            // NFC tag buttons (issue #241): omitted when nothing is held,
            // and an omitted block decodes to "no tag", the neutral the
            // encoder skipped. Framed span byte + ceil(span/8) bitmask.
            if (state.NfcTag != null)
            {
                // Span up to 256 (registry buttons 0..255 = a 256-element
                // array), stored as span-1 so the byte reaches index 255
                // (clamping to 255 dropped the tag at button 255).
                int span = Math.Min(state.NfcTag.Length, 256);
                bool any = false;
                for (int i = 0; i < span; i++) if (state.NfcTag[i]) { any = true; break; }
                if (any)
                {
                    present |= Block.Nfc;
                    destination[o++] = (byte)(span - 1);
                    int bytes = (span + 7) / 8;
                    for (int b = 0; b < bytes; b++)
                    {
                        byte mask = 0;
                        for (int bit = 0; bit < 8; bit++)
                        {
                            int idx = b * 8 + bit;
                            if (idx < span && state.NfcTag[idx]) mask |= (byte)(1 << bit);
                        }
                        destination[o++] = mask;
                    }
                }
            }

            // ── Extension tail (the presence mask above is full) ──
            BlockExt ext = BlockExt.None;
            if (caps.GyroAux) ext |= BlockExt.GyroAux;
            if (state.RingConStrain != 0f) ext |= BlockExt.RingCon;
            var analogKeys = state.AnalogKeys;
            if (analogKeys != null && analogKeys.Count > 0) ext |= BlockExt.AnalogKeys;
            if (state.Ir.Detected && state.Ir.Calibrated) ext |= BlockExt.IrCalibrated;
            if (state.MouseRawWheel != 0 || state.MouseRawWheelH != 0) ext |= BlockExt.MouseWheel;
            if (state.OwnButtonSixteen) ext |= BlockExt.OwnButtonSixteen;
            uint totals = 0;
            if (state.RelativeTotals != null)
                for (int i = 0; i < RelativeTotalSlots; i++)
                    if (state.RelativeTotals[i] != CustomInputState.NoTotal) totals |= 1u << i;
            if (totals != 0) ext |= BlockExt.RelativeTotals;
            if (ext != BlockExt.None)
            {
                destination[o++] = ExtMagic;
                int extAt = o;
                o += 2; // ext mask backfilled below
                if ((ext & BlockExt.GyroAux) != 0)
                    for (int i = 0; i < 3; i++) { BinaryPrimitives.WriteSingleLittleEndian(destination.Slice(o, 4), state.GyroAux[i]); o += 4; }
                if ((ext & BlockExt.RingCon) != 0)
                {
                    BinaryPrimitives.WriteSingleLittleEndian(destination.Slice(o, 4), state.RingConStrain); o += 4;
                }
                if ((ext & BlockExt.AnalogKeys) != 0)
                {
                    int count = Math.Min(analogKeys.Count, AnalogKeyInputState.MaxKeys);
                    destination[o++] = (byte)count;
                    for (int i = 0; i < count; i++)
                    {
                        BinaryPrimitives.WriteUInt16LittleEndian(destination.Slice(o, 2), (ushort)analogKeys.Codes[i]); o += 2;
                        o += WriteU16(destination, o, (int)MathF.Round(Math.Clamp(analogKeys.Depths[i], 0f, 1f) * 65535f));
                    }
                }
                if ((ext & BlockExt.MouseWheel) != 0)
                {
                    BinaryPrimitives.WriteInt32LittleEndian(destination.Slice(o, 4), state.MouseRawWheel); o += 4;
                    BinaryPrimitives.WriteInt32LittleEndian(destination.Slice(o, 4), state.MouseRawWheelH); o += 4;
                }
                if ((ext & BlockExt.RelativeTotals) != 0)
                {
                    BinaryPrimitives.WriteUInt32LittleEndian(destination.Slice(o, 4), totals); o += 4;
                    for (int i = 0; i < RelativeTotalSlots; i++)
                        if ((totals & (1u << i)) != 0) { BinaryPrimitives.WriteInt64LittleEndian(destination.Slice(o, 8), state.RelativeTotals[i]); o += 8; }
                }
                BinaryPrimitives.WriteUInt16LittleEndian(destination.Slice(extAt, 2), (ushort)ext);
            }

            BinaryPrimitives.WriteUInt16LittleEndian(destination.Slice(presenceAt, 2), (ushort)present);
            return o;
        }

        /// <summary>Encode to a right-sized array (convenience; allocates).</summary>
        public static byte[] Encode(CustomInputState state, Caps caps)
        {
            var buffer = new byte[MaxEncodedSize(state, caps)];
            int n = Encode(state, caps, buffer);
            return buffer[..n];
        }

        /// <summary>Conservative upper bound on the encoded size for this state — exact-allocation safe.</summary>
        public static int MaxEncodedSize(CustomInputState state, Caps caps)
        {
            int size = 3; // version + presence
            size += 3 + CustomInputState.MaxAxis * 2;
            size += 1 + CustomInputState.MaxSliders * 2;
            size += 1 + CustomInputState.MaxPovs * 2;
            size += 1 + (CustomInputState.MaxButtons / 8);
            if (caps.Gyro) size += 12;
            if (caps.Accel) size += 12;
            if (caps.AccelAux) size += 12;
            if (caps.GyroAux) size += 3 + 12; // ext magic + ext mask + 3 floats
            size += 3 + 4; // Ring-Con flex (1 float) with its own ext header: 3 bytes over when GyroAux opened the tail.
                           // The IR calibrated bit (#485) and the own button 16 bit (#600) have no payload, and this header also covers a tail either opens alone.
            size += 2; // battery
            if (state?.Touchpads != null)
            {
                size += 1;
                foreach (var pad in state.Touchpads) size += 2 + (pad?.MaxFingers ?? 0) * 9;
            }
            if (state?.Midi != null) size += 48 + 1 + MidiInputState.CcCount * 2 + 2;
            // Analog keys (#468) ride the ext tail: its 3-byte header when no
            // earlier ext block opened it, the count byte, 4 bytes a key.
            if (state?.AnalogKeys != null) size += 3 + 1 + Math.Min(state.AnalogKeys.Count, AnalogKeyInputState.MaxKeys) * 4;
            size += 8 + 4 + 8 + 8 + 1; // Ir (2 floats) + JoyConIr (1 float) + JoyCon2Mouse (2 floats) + MouseRaw (2 int32) + CapSense (1 byte)
            size += 1 + (255 / 8 + 1); // NFC: span byte + up to 32 bitmask bytes
            size += 8; // mouse wheels (2 int32) in the ext tail (#600), whose header is counted above
            if (state?.RelativeTotals != null) size += 4 + RelativeTotalSlots * 8; // under the same header
            return size;
        }

        // ── Decode ──────────────────────────────────────────────────────────

        /// <summary>Decode into a fresh state (convenience; allocates).</summary>
        public static CustomInputState Decode(ReadOnlySpan<byte> payload)
        {
            var state = new CustomInputState();
            DecodeInto(payload, state);
            return state;
        }

        /// <summary>A fresh state at the wire neutral (sticks centered at 32768,
        /// triggers/sliders 0, POVs centered, nothing pressed). This is what an
        /// empty frame decodes to, and the right starting point for a receive-side
        /// buffer — a default-constructed CustomInputState leaves sticks at 0.</summary>
        public static CustomInputState CreateNeutral()
        {
            var state = new CustomInputState();
            ResetToNeutral(state);
            return state;
        }

        /// <summary>
        /// Decode into a reusable target (pooling-friendly: no allocation when the
        /// target's MIDI / touchpad shape already matches). Resets the target to
        /// neutral first, so the result depends only on this frame. Returns false
        /// on a malformed, truncated, or unknown-version payload, leaving the
        /// target reset-to-neutral rather than half-applied.
        /// </summary>
        public static bool DecodeInto(ReadOnlySpan<byte> payload, CustomInputState target)
        {
            if (target == null) throw new ArgumentNullException(nameof(target));
            ResetToNeutral(target);

            try
            {
                int o = 0;
                if (payload.Length < 3) return false;
                if (payload[o++] != Version) return false;
                var present = (Block)BinaryPrimitives.ReadUInt16LittleEndian(payload.Slice(o, 2)); o += 2;

                if ((present & Block.Axis) != 0)
                {
                    var mask = payload.Slice(o, 3); o += 3;
                    for (int i = 0; i < CustomInputState.MaxAxis; i++)
                        if ((mask[i >> 3] & (1 << (i & 7))) != 0) { target.Axis[i] = ReadU16(payload, ref o); }
                }

                if ((present & Block.Sliders) != 0)
                {
                    byte mask = payload[o++];
                    for (int i = 0; i < CustomInputState.MaxSliders; i++)
                        if ((mask & (1 << i)) != 0) target.Sliders[i] = ReadU16(payload, ref o);
                }

                if ((present & Block.Povs) != 0)
                {
                    byte mask = payload[o++];
                    for (int i = 0; i < CustomInputState.MaxPovs; i++)
                        if ((mask & (1 << i)) != 0) target.Povs[i] = ReadU16(payload, ref o);
                }

                if ((present & Block.Buttons) != 0)
                {
                    int maskLen = payload[o++];
                    var bytes = payload.Slice(o, maskLen); o += maskLen;
                    int bits = Math.Min(maskLen * 8, CustomInputState.MaxButtons);
                    for (int i = 0; i < bits; i++)
                        target.Buttons[i] = (bytes[i >> 3] & (1 << (i & 7))) != 0;
                }

                // Every float block rejects non-finite values (NaN/Inf), failing
                // closed like the rest of the decode: consumer-side EMA smoothing
                // (gyro, IR) latches NaN permanently once poisoned, and the encoder
                // ships owner sensor floats unsanitized. Mirrors the HapticTone
                // finiteness gate in OutputEffectCodec.
                if ((present & Block.Gyro) != 0)
                    for (int i = 0; i < 3; i++)
                    {
                        float v = BinaryPrimitives.ReadSingleLittleEndian(payload.Slice(o, 4)); o += 4;
                        if (!float.IsFinite(v)) { ResetToNeutral(target); return false; }
                        target.Gyro[i] = v;
                    }

                if ((present & Block.Accel) != 0)
                    for (int i = 0; i < 3; i++)
                    {
                        float v = BinaryPrimitives.ReadSingleLittleEndian(payload.Slice(o, 4)); o += 4;
                        if (!float.IsFinite(v)) { ResetToNeutral(target); return false; }
                        target.Accel[i] = v;
                    }

                if ((present & Block.Battery) != 0)
                {
                    // Decode clamps like the encoder does (line ~168): a version-skewed
                    // peer must not push out-of-contract percentages to UI/DSU consumers.
                    target.BatteryPercent = Math.Clamp((int)(sbyte)payload[o++], -1, 100);
                    target.BatteryCharging = payload[o++] != 0;
                }

                if ((present & Block.Touchpad) != 0)
                {
                    int padCount = payload[o++];
                    EnsureTouchpadShape(target, padCount, payload, o);
                    for (int p = 0; p < padCount; p++)
                    {
                        int fingers = payload[o++];
                        bool clicked = payload[o++] != 0;
                        var pad = target.Touchpads[p];
                        if (pad != null) pad.Clicked = clicked;
                        for (int f = 0; f < fingers; f++)
                        {
                            bool down = payload[o++] != 0;
                            short cid = BinaryPrimitives.ReadInt16LittleEndian(payload.Slice(o, 2)); o += 2;
                            int x = ReadU16(payload, ref o);
                            int y = ReadU16(payload, ref o);
                            int pr = ReadU16(payload, ref o);
                            if (pad != null && f < pad.MaxFingers)
                            {
                                pad.FingerDown[f] = down;
                                pad.FingerContactId[f] = cid;
                                pad.FingerX[f] = U16ToNorm(x);
                                pad.FingerY[f] = U16ToNorm(y);
                                pad.FingerPressure[f] = U16ToNorm(pr);
                            }
                        }
                    }
                }

                if ((present & Block.Midi) != 0)
                {
                    target.Midi ??= new MidiInputState();
                    var midi = target.Midi;
                    Array.Clear(midi.Notes); Array.Clear(midi.Cc); Array.Clear(midi.CcUp); Array.Clear(midi.CcDown);
                    o += ReadBitmask128(payload, o, midi.Notes);
                    o += ReadBitmask128(payload, o, midi.CcUp);
                    o += ReadBitmask128(payload, o, midi.CcDown);
                    int ccCount = payload[o++];
                    for (int i = 0; i < ccCount; i++) { int idx = payload[o++]; byte val = payload[o++]; if (idx < MidiInputState.CcCount) midi.Cc[idx] = val; }
                    midi.PitchBend = ReadU16(payload, ref o);
                }

                if ((present & Block.Ir) != 0)
                {
                    float ix = BinaryPrimitives.ReadSingleLittleEndian(payload.Slice(o, 4));
                    float iy = BinaryPrimitives.ReadSingleLittleEndian(payload.Slice(o + 4, 4));
                    if (!float.IsFinite(ix) || !float.IsFinite(iy)) { ResetToNeutral(target); return false; }
                    target.Ir = new WiiIrState { X = ix, Y = iy, Detected = true };
                    o += 8;
                }

                if ((present & Block.JoyConIr) != 0)
                {
                    float v = BinaryPrimitives.ReadSingleLittleEndian(payload.Slice(o, 4));
                    if (!float.IsFinite(v)) { ResetToNeutral(target); return false; }
                    target.JoyConIrIntensity = v;
                    o += 4;
                }

                if ((present & Block.JoyCon2Mouse) != 0)
                {
                    float dx = BinaryPrimitives.ReadSingleLittleEndian(payload.Slice(o, 4));
                    float dy = BinaryPrimitives.ReadSingleLittleEndian(payload.Slice(o + 4, 4));
                    if (!float.IsFinite(dx) || !float.IsFinite(dy)) { ResetToNeutral(target); return false; }
                    target.JoyCon2MouseDX = dx;
                    target.JoyCon2MouseDY = dy;
                    o += 8;
                }

                if ((present & Block.AccelAux) != 0)
                    for (int i = 0; i < 3; i++)
                    {
                        float v = BinaryPrimitives.ReadSingleLittleEndian(payload.Slice(o, 4)); o += 4;
                        if (!float.IsFinite(v)) { ResetToNeutral(target); return false; }
                        target.AccelAux[i] = v;
                    }

                if ((present & Block.MouseRaw) != 0)
                {
                    // int32 counts, no finiteness gate to mirror (integers).
                    target.MouseRawDX = BinaryPrimitives.ReadInt32LittleEndian(payload.Slice(o, 4)); o += 4;
                    target.MouseRawDY = BinaryPrimitives.ReadInt32LittleEndian(payload.Slice(o, 4)); o += 4;
                }

                if ((present & Block.CapSense) != 0)
                {
                    byte touched = payload[o++];
                    target.CapSense ??= new bool[CapSenseWireSlots];
                    int n = Math.Min(target.CapSense.Length, CapSenseWireSlots);
                    for (int i = 0; i < n; i++)
                        target.CapSense[i] = (touched & (1 << i)) != 0;
                }

                if ((present & Block.Nfc) != 0)
                {
                    int span = payload[o++] + 1; // stored as span-1
                    int bytes = (span + 7) / 8;
                    if (target.NfcTag == null || target.NfcTag.Length < span)
                        target.NfcTag = new bool[span];
                    else
                        Array.Clear(target.NfcTag, 0, target.NfcTag.Length);
                    for (int b = 0; b < bytes; b++)
                    {
                        byte mask = payload[o++];
                        for (int bit = 0; bit < 8; bit++)
                        {
                            int idx = b * 8 + bit;
                            if (idx < span) target.NfcTag[idx] = (mask & (1 << bit)) != 0;
                        }
                    }
                }

                // ── Extension tail (post-Nfc blocks; the mask is full) ──
                // Presence is positional: the tail exists only when the magic
                // byte is the next thing in the frame. A peer that predates
                // the tail simply never writes one, and a frame that ends here
                // is complete, so this is a "maybe" read, never a required one.
                target.OwnButtonSixteen = false;
                if (o + 3 <= payload.Length && payload[o] == ExtMagic)
                {
                    o++;
                    var ext = (BlockExt)BinaryPrimitives.ReadUInt16LittleEndian(payload.Slice(o, 2)); o += 2;
                    if ((ext & BlockExt.GyroAux) != 0)
                        for (int i = 0; i < 3; i++)
                        {
                            float v = BinaryPrimitives.ReadSingleLittleEndian(payload.Slice(o, 4)); o += 4;
                            // Fail closed on non-finite, the AccelAux rule: a
                            // hostile NaN must not reach the tuning chain.
                            if (!float.IsFinite(v)) { ResetToNeutral(target); return false; }
                            target.GyroAux[i] = v;
                        }
                    if ((ext & BlockExt.RingCon) != 0)
                    {
                        float v = BinaryPrimitives.ReadSingleLittleEndian(payload.Slice(o, 4)); o += 4;
                        if (!float.IsFinite(v)) { ResetToNeutral(target); return false; }
                        target.RingConStrain = v;
                    }
                    if ((ext & BlockExt.AnalogKeys) != 0)
                    {
                        int count = payload[o++];
                        // A count past the state's capacity is a hostile or
                        // corrupt frame, not a keyboard: fail closed.
                        if (count > AnalogKeyInputState.MaxKeys) { ResetToNeutral(target); return false; }
                        target.AnalogKeys ??= new AnalogKeyInputState();
                        target.AnalogKeys.ResetForReuse();
                        for (int i = 0; i < count; i++)
                        {
                            int code = BinaryPrimitives.ReadUInt16LittleEndian(payload.Slice(o, 2)); o += 2;
                            int depth = ReadU16(payload, ref o);
                            target.AnalogKeys.Set(code, depth / 65535f);
                        }
                    }
                    if ((ext & BlockExt.IrCalibrated) != 0 && target.Ir.Detected)
                        target.Ir.Calibrated = true;
                    if ((ext & BlockExt.OwnButtonSixteen) != 0)
                        target.OwnButtonSixteen = true;
                    if ((ext & BlockExt.MouseWheel) != 0)
                    {
                        target.MouseRawWheel = BinaryPrimitives.ReadInt32LittleEndian(payload.Slice(o, 4)); o += 4;
                        target.MouseRawWheelH = BinaryPrimitives.ReadInt32LittleEndian(payload.Slice(o, 4)); o += 4;
                    }
                    if ((ext & BlockExt.RelativeTotals) != 0)
                    {
                        uint totals = BinaryPrimitives.ReadUInt32LittleEndian(payload.Slice(o, 4)); o += 4;
                        if (target.RelativeTotals == null)
                        {
                            target.RelativeTotals = new long[RelativeTotalSlots];
                            Array.Fill(target.RelativeTotals, CustomInputState.NoTotal);
                        }
                        for (int i = 0; i < RelativeTotalSlots; i++)
                            if ((totals & (1u << i)) != 0) { target.RelativeTotals[i] = BinaryPrimitives.ReadInt64LittleEndian(payload.Slice(o, 8)); o += 8; }
                    }
                }

                return o <= payload.Length;
            }
            catch
            {
                // Any malformed, truncated, or oversized field fails closed:
                // span indexing throws IndexOutOfRangeException and slicing throws
                // ArgumentOutOfRangeException, so a network parser facing hostile
                // input catches both (and anything else) and leaves the target
                // reset-to-neutral rather than crashing or half-applied.
                ResetToNeutral(target);
                return false;
            }
        }

        private static void ResetToNeutral(CustomInputState s)
        {
            for (int i = 0; i < CustomInputState.MaxAxis; i++) s.Axis[i] = AxisNeutral(i);
            Array.Clear(s.Sliders);
            for (int i = 0; i < CustomInputState.MaxPovs; i++) s.Povs[i] = -1;
            Array.Clear(s.Buttons);
            Array.Clear(s.Gyro);
            Array.Clear(s.Accel);
            Array.Clear(s.AccelAux);
            Array.Clear(s.GyroAux);
            s.BatteryPercent = -1;
            s.BatteryCharging = false;
            s.OwnButtonSixteen = false;
            s.Ir = default;
            s.JoyConIrIntensity = 0f;
            s.RingConStrain = 0f;
            s.JoyCon2MouseDX = 0f;
            s.JoyCon2MouseDY = 0f;
            s.MouseRawDX = 0;
            s.MouseRawDY = 0;
            s.MouseRawWheel = 0;
            s.MouseRawWheelH = 0;
            if (s.CapSense != null) Array.Clear(s.CapSense);
            if (s.NfcTag != null) Array.Clear(s.NfcTag);
            if (s.RelativeTotals != null) Array.Fill(s.RelativeTotals, CustomInputState.NoTotal);
            s.AnalogKeys?.ResetForReuse();
            if (s.Midi != null)
            {
                // The decode contract promises "reset-to-neutral rather than
                // half-applied"; without this the previous frame's MIDI state
                // survived a malformed frame or a link drop.
                Array.Clear(s.Midi.Notes); Array.Clear(s.Midi.Cc);
                Array.Clear(s.Midi.CcUp); Array.Clear(s.Midi.CcDown);
                s.Midi.PitchBend = MidiInputState.PitchBendCenter;
            }
            if (s.Touchpads != null)
                foreach (var pad in s.Touchpads)
                    if (pad != null)
                    {
                        pad.Clicked = false;
                        for (int f = 0; f < pad.MaxFingers; f++)
                        {
                            pad.FingerDown[f] = false; pad.FingerContactId[f] = -1;
                            pad.FingerX[f] = 0; pad.FingerY[f] = 0; pad.FingerPressure[f] = 0;
                        }
                    }
        }

        private static void EnsureTouchpadShape(CustomInputState target, int padCount, ReadOnlySpan<byte> payload, int afterPadCountOffset)
        {
            // Peek each pad's maxFingers to allocate a matching shape only when it
            // differs, so the steady state reuses the existing arrays.
            bool matches = target.Touchpads != null && target.Touchpads.Length == padCount;
            int peek = afterPadCountOffset;
            var fingerCounts = padCount > 0 ? new int[padCount] : Array.Empty<int>();
            for (int p = 0; p < padCount; p++)
            {
                int fingers = payload[peek];
                fingerCounts[p] = fingers;
                if (matches && (target.Touchpads[p]?.MaxFingers ?? -1) != fingers) matches = false;
                peek += 2 + fingers * 9; // maxFingers + clicked + fingers*(down+cid2+x2+y2+pr2)
            }
            if (matches) return;
            var pads = new TouchpadInputState[padCount];
            for (int p = 0; p < padCount; p++) pads[p] = new TouchpadInputState(fingerCounts[p]);
            target.Touchpads = pads;
        }

        // ── Field helpers ───────────────────────────────────────────────────

        private static int WriteU16(Span<byte> dst, int offset, int value)
        {
            BinaryPrimitives.WriteUInt16LittleEndian(dst.Slice(offset, 2), (ushort)Math.Clamp(value, 0, 65535));
            return 2;
        }

        private static int ReadU16(ReadOnlySpan<byte> src, ref int offset)
        {
            int v = BinaryPrimitives.ReadUInt16LittleEndian(src.Slice(offset, 2));
            offset += 2;
            return v;
        }

        private static int WriteBitmask128(Span<byte> dst, int offset, bool[] bits)
        {
            var span = dst.Slice(offset, 16);
            span.Clear();
            int n = Math.Min(bits.Length, 128);
            for (int i = 0; i < n; i++) if (bits[i]) span[i >> 3] |= (byte)(1 << (i & 7));
            return 16;
        }

        private static int ReadBitmask128(ReadOnlySpan<byte> src, int offset, bool[] bits)
        {
            var span = src.Slice(offset, 16);
            int n = Math.Min(bits.Length, 128);
            for (int i = 0; i < n; i++) bits[i] = (span[i >> 3] & (1 << (i & 7))) != 0;
            return 16;
        }

        private static int NormToU16(float v) => (int)MathF.Round(Math.Clamp(v, 0f, 1f) * 65535f);
        private static float U16ToNorm(int v) => v / 65535f;
    }
}
