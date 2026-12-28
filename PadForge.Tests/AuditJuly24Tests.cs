using System;
using PadForge.Common.Input;
using PadForge.Engine;
using PadForge.Engine.Data;
using PadForge.ViewModels;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>
    /// Contract locks for the 2026-07-24 whole-codebase audit. Each test
    /// fails if its fix is reverted (mutation-verified), so the contracts
    /// cannot silently regress.
    /// </summary>
    [Collection("SettingsManagerStatics")]
    public class AuditJuly24Tests
    {
        /// <summary>R2 (data loss): the KBM legacy-merge grammar
        /// must accept the horizontal wheel. KbmScrollH / KbmScrollHNeg are
        /// real targets (MappingTranslation), and a target the migrator
        /// rejects rebuilds no row, which the clear-then-rewrite save then
        /// wipes.</summary>
        [Theory]
        [InlineData("KbmScrollH")]
        [InlineData("KbmScrollHNeg")]
        [InlineData("KbmScroll")]
        [InlineData("KbmScrollNeg")]
        [InlineData("KbmMouseX")]
        [InlineData("KbmMouseYNeg")]
        public void KbmDictionaryTargets_SurviveTheLegacyMerge(string key)
        {
            var ps = new PadSetting();
            ps.SetKbmMapping(key, "Button 3");
            // The setter writes the in-memory dict; the migrator reads the
            // serialized array, which is what a loaded profile carries.
            ps.FlushKbmMappings();

            var ms = MappingSetMigrator.BuildFromLegacy(0, new[]
            {
                (DeviceGuid: "11111111-1111-1111-1111-111111111111",
                 PadSetting: ps,
                 IsGamepadEligible: false),
            });

            string wanted = key.EndsWith("Neg", StringComparison.Ordinal)
                ? key.Substring(0, key.Length - 3)
                : key;
            Assert.Contains(ms.Rows, r =>
                string.Equals(r.Target, wanted, StringComparison.Ordinal));
        }

        /// <summary>R3 (#238 audit): Toggle consumes its trigger button on
        /// BOTH presses when ConsumeTriggerButtons is set. The unlatch press
        /// drives the latch false and clears IsExecuting, so a gate keyed on
        /// those two leaked the physical press to the game.</summary>
        [Fact]
        public void Toggle_ConsumesTheTriggerOnTheUnlatchPress()
        {
            var im = new InputManager();
            var m = new MacroItem
            {
                Name = "T",
                IsEnabled = true,
                PadIndex = 0,
                TriggerButtons = Gamepad.A,
                TriggerMode = MacroTriggerMode.Toggle,
                RepeatMode = MacroRepeatMode.Once,
                ConsumeTriggerButtons = true,
            };
            m.Actions.Add(new MacroAction
            {
                Type = MacroActionType.AxisSet,
                AxisTarget = MacroAxisTarget.LeftTrigger,
                AxisValue = 20000,
            });
            var macros = new[] { m };

            ushort Tick(bool held)
            {
                var gp = new Gamepad { Buttons = held ? Gamepad.A : (ushort)0 };
                im.EvaluateSlotMacros(ref gp, macros);
                return gp.Buttons;
            }

            Assert.Equal(0, Tick(true));   // press 1: latches, consumed
            Tick(false);                    // release: latch holds
            // Press 2 unlatches. The button must STILL be eaten, or the
            // game sees a press the macro was configured to swallow.
            Assert.Equal(0, Tick(true));
        }

        /// <summary>R13 (#241): the device-list v3 capability tail carries
        /// HasNfcReader across Remote Link, so a consumer can discover a
        /// remote reader instead of guessing from VID/PID. The v1 caps byte
        /// was exhausted at bit 128, and an old peer that stops before the
        /// tail must decode cleanly with the flag simply false.</summary>
        [Fact]
        public void DeviceList_CarriesNfcReaderAcrossTheWire()
        {
            var src = new PadForge.Engine.RemoteLink.RemotePeerDeviceInfo
            {
                Slot = 3,
                PeerLocalDeviceId = "dev-1",
                Name = "Nintendo Switch Pro Controller",
                VendorId = 0x057E,
                ProductId = 0x2009,
                HasRumble = true,
                HasAccelAux = true,   // the bit that exhausted the v1 byte
                Online = true,
                HasNfcReader = true,
            };

            var round = PadForge.Engine.RemoteLink.LinkConnection.DecodeDeviceList(
                PadForge.Engine.RemoteLink.LinkConnection.EncodeDeviceList(new[] { src }));

            Assert.Single(round);
            Assert.True(round[0].HasNfcReader);
            // The v1 fields must survive the added tail unchanged.
            Assert.True(round[0].HasRumble);
            Assert.True(round[0].HasAccelAux);
            Assert.True(round[0].Online);
            Assert.Equal(0x2009, round[0].ProductId);
        }

        /// <summary>A peer WITHOUT a reader must not advertise one, so the
        /// consumer's picker offers nothing that cannot fire.</summary>
        [Fact]
        public void DeviceList_NfcReaderFalseSurvivesRoundTrip()
        {
            var src = new PadForge.Engine.RemoteLink.RemotePeerDeviceInfo
            {
                Slot = 0,
                PeerLocalDeviceId = "dev-2",
                Name = "Xbox Controller",
                VendorId = 0x045E,
                ProductId = 0x02FD,
                HasNfcReader = false,
            };
            var round = PadForge.Engine.RemoteLink.LinkConnection.DecodeDeviceList(
                PadForge.Engine.RemoteLink.LinkConnection.EncodeDeviceList(new[] { src }));
            Assert.False(round[0].HasNfcReader);
        }

        /// <summary>R10: switching fire mode mid-run ends the run. What the
        /// old mode STARTED outlived the switch, and the new mode's stop
        /// conditions never match a run it did not begin, so an
        /// all-continuous sequence asserted forever and no later press could
        /// restart the macro. The engine ends the run in its next pass, with
        /// what the old mode ARMED.</summary>
        [Fact]
        public void ChangingFireMode_EndsAnExecutingRun()
        {
            var m = new MacroItem
            {
                Name = "M",
                IsEnabled = true,
                TriggerMode = MacroTriggerMode.Toggle,
                EngineTriggerMode = MacroTriggerMode.Toggle,
                IsExecuting = true,
                CurrentActionIndex = 3,
                ComboResumeIndex = 2,
                AwaitReleaseAfterBreak = true,
                ToggleTriggerLatched = true,
                ToggleRawWasActive = true,
            };

            m.TriggerMode = MacroTriggerMode.OnPress;
            var gp = new Gamepad();
            new InputManager().EvaluateSlotMacros(ref gp, new[] { m });

            Assert.False(m.IsExecuting);
            Assert.Equal(0, m.CurrentActionIndex);
            Assert.Equal(0, m.ComboResumeIndex);
            Assert.False(m.AwaitReleaseAfterBreak);
            Assert.False(m.ToggleTriggerLatched);
            Assert.False(m.ToggleRawWasActive);
        }

        /// <summary>R7: the combined gen-1 Joy-Con pair is on
        /// Bluetooth unless SDL's GUID says otherwise, but its synthetic SDL
        /// path carries no BT marker, so the transport gate refused it and
        /// its NFC reader never armed while the picker still offered the
        /// pair's tag sources.</summary>
        [Fact]
        public void CombinedJoyConPair_ClassifiesAsBluetooth()
        {
            Assert.True(PadForge.Common.DeviceTransport.IsBluetooth(
                "nintendo_joycons_combined", 0x057E, 0x2008));
            // A single Joy-Con still needs a real BT path marker, and a
            // USB Switch Pro must stay non-Bluetooth (the NFC arming gate
            // depends on that half).
            Assert.False(PadForge.Common.DeviceTransport.IsBluetooth(
                @"\\?\HID#VID_057E&PID_2009#6&abc&0&0000", 0x057E, 0x2009));
        }

        private const string WirelessPair = "050000007e0500000820000000006800";
        private const string DockedPair = "030000007e0500000820000000006800";

        /// <summary>A pair docked in the charging grip carries the wireless
        /// pair's product and path. Its GUID names the USB bus, and no
        /// Bluetooth fact holds for it: neither the link shown, nor the NFC
        /// reader, nor the tones, which go to a Joy-Con's own node.</summary>
        [Fact]
        public void ADockedJoyConPair_IsNotOnBluetooth()
        {
            const string path = "nintendo_joycons_combined";
            Assert.True(PadForge.Common.DeviceTransport.IsBluetooth(path, 0x057E, 0x2008, WirelessPair));
            Assert.False(PadForge.Common.DeviceTransport.IsBluetooth(path, 0x057E, 0x2008, DockedPair));
            Assert.Equal(PadForge.Common.DeviceLink.Bluetooth, PadForge.Common.DeviceTransport.LinkOf(path, 0x057E, 0x2008, WirelessPair));
            Assert.Equal(PadForge.Common.DeviceLink.None, PadForge.Common.DeviceTransport.LinkOf(path, 0x057E, 0x2008, DockedPair));

            UserDevice Pair(string guid) => new() { VendorId = 0x057E, ProdId = 0x2008, DevicePath = path, SdlGuid = guid };
            Assert.True(HapticToneService.DeviceHasHaptics(Pair(WirelessPair)));
            Assert.True(HapticToneService.DeviceHasHaptics(Pair(null)));
            Assert.False(HapticToneService.DeviceHasHaptics(Pair(DockedPair)));
        }

        /// <summary>The pair keeps its record, path and product when it is
        /// docked, so its row learns of it from the GUID alone.</summary>
        [Fact]
        public void ADockedJoyConPairsRow_ShowsNoBluetoothLink()
        {
            var row = new DeviceRowViewModel { VendorId = 0x057E, ProductId = 0x2008, DevicePath = "nintendo_joycons_combined", SdlGuid = WirelessPair };
            Assert.Equal((true, PadForge.Common.DeviceLink.Bluetooth, true), (row.IsBluetoothLink, row.Link, row.ShowRegisterNfcTag));
            var raised = new System.Collections.Generic.HashSet<string>();
            row.PropertyChanged += (_, e) => raised.Add(e.PropertyName);
            row.SdlGuid = DockedPair;
            Assert.Equal((false, PadForge.Common.DeviceLink.None, false), (row.IsBluetoothLink, row.Link, row.ShowRegisterNfcTag));
            Assert.Superset(new System.Collections.Generic.HashSet<string>
            {
                nameof(row.IsBluetoothLink), nameof(row.Link), nameof(row.ShowRegisterNfcTag), nameof(row.LineFacts),
            }, raised);
        }
    }
}
