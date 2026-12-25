using System;
using System.IO;
using PadForge.Common.Input;
using PadForge.Engine;
using PadForge.Engine.Data;
using PadForge.Services;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>The clipboard's last uncarried family: rumble audio (#236),
    /// gamepad SOCD (#240) and Keep Awake (#270).
    ///
    /// <para>Every other container copy already carried these.
    /// CloneMappingSetDeep carried them for profile snapshots and the
    /// whole-slot Copy From carried them in process, so a user who used Copy
    /// From saw them travel and a user who used Copy / Paste did not, with a
    /// tooltip claiming to carry all settings either way.</para>
    ///
    /// <para>The reason it read as deliberate: ApplySlotMappingSetFromRows
    /// re-seeds the DESTINATION's copies across its fresh-set swap, which is
    /// correct on its own. That is a floor for callers carrying nothing, not
    /// an exclusion, and the carry leg simply did not exist.</para></summary>
    [Collection("SettingsManagerStatics")]
    public class SlotSetExtrasClipboardTests
    {
        private const int Slot = 0;

        private static MappingSet Authored() => new()
        {
            RumbleAudio = new RumbleAudioConfig
            {
                Enabled = true,
                EndpointId = "{0.0.0.00000000}.{aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee}",
                MasterGainPercent = 73,
                MinimumOutputPercent = 18,
                ResponseCurvePercent = 45,
                ChannelMode = "Stereo",
            },
            SocdMode = "Neutral",
            SocdPairs = "DPadLeft|DPadRight",
            KeepAwakeEnabled = true,
            KeepAwakeAxis = "LeftThumbX",
            KeepAwakeDeflection = 42,
            KeepAwakeMotion = true,
        };

        private static MappingSet Blank() => new();

        /// <summary>SlotMappingSets is global static state, so every test
        /// here restores what it found. Without this the suite's other
        /// SettingsManagerStatics members inherit a slot full of a bass-shaker
        /// config they never authored.</summary>
        private static IDisposable Seed(MappingSet ms)
        {
            var saved = (MappingSet[])SettingsManager.SlotMappingSets.Clone();
            SettingsManager.SlotMappingSets[Slot] = ms;
            return new Restore(saved);
        }

        /// <summary>Swap the slot again inside a test that already holds a
        /// Seed. The first Seed captured the original array, so only one
        /// restore is needed and a second would shadow it.</summary>
        private static void Reseed(MappingSet ms)
            => SettingsManager.SlotMappingSets[Slot] = ms;

        private sealed class Restore : IDisposable
        {
            private readonly MappingSet[] _saved;
            public Restore(MappingSet[] saved) { _saved = saved; }
            public void Dispose()
            {
                for (int i = 0; i < _saved.Length; i++)
                    SettingsManager.SlotMappingSets[i] = _saved[i];
            }
        }

        // ── copy side ───────────────────────────────────────────────────────

        [Fact]
        public void Build_CarriesEveryFieldOfTheFamily()
        {
            using var _s = Seed(Authored());
            string json = InputService.BuildSlotSetExtrasJson(Slot);
            Assert.False(string.IsNullOrEmpty(json));

            // Round-trip it through the applier onto a blank set: that proves
            // the JSON carries the values, not merely that it is non-empty.
            Reseed(Blank());
            InputService.ApplySlotSetExtrasJson(Slot, json, sameLayout: true);
            var got = SettingsManager.SlotMappingSets[Slot];

            Assert.NotNull(got.RumbleAudio);
            Assert.True(got.RumbleAudio.Enabled);
            Assert.Equal(73, got.RumbleAudio.MasterGainPercent);
            Assert.Equal(18, got.RumbleAudio.MinimumOutputPercent);
            Assert.Equal(45, got.RumbleAudio.ResponseCurvePercent);
            Assert.Equal("Stereo", got.RumbleAudio.ChannelMode);
            Assert.Equal("Neutral", got.SocdMode);
            Assert.Equal("DPadLeft|DPadRight", got.SocdPairs);
            Assert.True(got.KeepAwakeEnabled);
            Assert.Equal("LeftThumbX", got.KeepAwakeAxis);
            Assert.Equal(42, got.KeepAwakeDeflection);
            Assert.True(got.KeepAwakeMotion);
        }

        /// <summary>Whole-slot copying carries defaults so a clean source
        /// clears the destination's previous configuration.</summary>
        [Fact]
        public void Build_OnAnEmptySlot_ClearsTheDestinationsExtras()
        {
            using var _s = Seed(Blank());
            string json = InputService.BuildSlotSetExtrasJson(Slot);
            Reseed(Authored());
            InputService.ApplySlotSetExtrasJson(Slot, json, sameLayout: true);
            var got = SettingsManager.SlotMappingSets[Slot];
            Assert.Null(got.RumbleAudio);
            Assert.Equal("", got.SocdMode);
            Assert.Equal("", got.SocdPairs);
            Assert.False(got.KeepAwakeEnabled);
            Assert.Equal("", got.KeepAwakeAxis);
            Assert.Equal(0, got.KeepAwakeDeflection);
            Assert.False(got.KeepAwakeMotion);
        }

        /// <summary>Each authored field survives without relying on another field.</summary>
        [Theory]
        [InlineData("rumble")]
        [InlineData("socdmode")]
        [InlineData("socdpairs")]
        [InlineData("keepawake")]
        [InlineData("keepawakeaxis")]
        [InlineData("keepawakedeflection")]
        [InlineData("keepawakemotion")]
        public void Build_CarriesEachAuthoredFieldOnItsOwn(string which)
        {
            var ms = Blank();
            switch (which)
            {
                case "rumble": ms.RumbleAudio = new RumbleAudioConfig(); break;
                case "socdmode": ms.SocdMode = "Neutral"; break;
                case "socdpairs": ms.SocdPairs = "DPadLeft|DPadRight"; break;
                case "keepawake": ms.KeepAwakeEnabled = true; break;
                case "keepawakeaxis": ms.KeepAwakeAxis = "LeftThumbX"; break;
                case "keepawakedeflection": ms.KeepAwakeDeflection = 5; break;
                case "keepawakemotion": ms.KeepAwakeMotion = true; break;
            }
            using var _s = Seed(ms);
            string json = InputService.BuildSlotSetExtrasJson(Slot);
            Reseed(Blank());
            InputService.ApplySlotSetExtrasJson(Slot, json, sameLayout: true);
            var got = SettingsManager.SlotMappingSets[Slot];
            switch (which)
            {
                case "rumble": Assert.NotNull(got.RumbleAudio); break;
                case "socdmode": Assert.Equal("Neutral", got.SocdMode); break;
                case "socdpairs": Assert.Equal("DPadLeft|DPadRight", got.SocdPairs); break;
                case "keepawake": Assert.True(got.KeepAwakeEnabled); break;
                case "keepawakeaxis": Assert.Equal("LeftThumbX", got.KeepAwakeAxis); break;
                case "keepawakedeflection": Assert.Equal(5, got.KeepAwakeDeflection); break;
                case "keepawakemotion": Assert.True(got.KeepAwakeMotion); break;
            }
        }

        // ── the endpoint contract ───────────────────────────────────────────

        /// <summary>EndpointId travels verbatim. Blanking it on a foreign
        /// machine would mean "system default render endpoint", which is
        /// exactly the route-bass-to-the-laptop-speakers outcome
        /// RumbleAudioConfig's fail-closed contract exists to prevent. An
        /// unresolved endpoint already fails closed with the selection
        /// preserved, so carrying it is both safe and the only option that
        /// keeps the user's choice when the config comes home.</summary>
        [Fact]
        public void Apply_CarriesTheEndpointVerbatim()
        {
            var src = Authored();
            using var _s = Seed(src);
            string json = InputService.BuildSlotSetExtrasJson(Slot);

            Reseed(Blank());
            InputService.ApplySlotSetExtrasJson(Slot, json, sameLayout: true);

            Assert.Equal(src.RumbleAudio.EndpointId,
                         SettingsManager.SlotMappingSets[Slot].RumbleAudio.EndpointId);
        }

        /// <summary>Source and destination end up with independent configs,
        /// so two slots cannot end up editing one shaker setup.
        ///
        /// <para>What actually guarantees that is the JSON boundary: Build
        /// returns a string and Apply takes one, so identity cannot survive
        /// the trip by signature. A mutation run confirmed as much, since
        /// removing either Clone() leaves this green. Both Clone() calls stay
        /// as belt and braces for a future caller that hands a snapshot across
        /// without the wire, and this test pins the property that matters to
        /// the user rather than the mechanism that currently provides
        /// it.</para></summary>
        [Fact]
        public void Apply_LeavesSourceAndDestinationIndependent()
        {
            var src = Authored();
            using var _s = Seed(src);
            string json = InputService.BuildSlotSetExtrasJson(Slot);

            Reseed(Blank());
            InputService.ApplySlotSetExtrasJson(Slot, json, sameLayout: true);
            var applied = SettingsManager.SlotMappingSets[Slot].RumbleAudio;

            Assert.NotSame(src.RumbleAudio, applied);
            applied.MasterGainPercent = 11;
            Assert.Equal(73, src.RumbleAudio.MasterGainPercent);
        }

        // ── the SOCD-only layout gate ───────────────────────────────────────

        /// <summary>SOCD's pair grammar is slot-type dependent (target names
        /// on a gamepad slot against Extended indices on an Extended one), so
        /// a cross-layout paste must not carry pairs that would parse to
        /// nothing. Rumble audio and Keep Awake name an endpoint and an axis,
        /// neither of which changes meaning with the output type, so
        /// blanket-gating the whole family would drop a bass-shaker setup for
        /// a reason that has nothing to do with bass shakers.</summary>
        [Fact]
        public void Apply_CrossLayout_KeepsTheDestinationsSocdAndCarriesTheRest()
        {
            using var _s = Seed(Authored());
            string json = InputService.BuildSlotSetExtrasJson(Slot);

            var dst = Blank();
            dst.SocdMode = "Off";
            dst.SocdPairs = "";
            Reseed(dst);

            InputService.ApplySlotSetExtrasJson(Slot, json, sameLayout: false);
            var got = SettingsManager.SlotMappingSets[Slot];

            Assert.Equal("Off", got.SocdMode);
            Assert.Equal("", got.SocdPairs);
            // Everything else still crossed.
            Assert.NotNull(got.RumbleAudio);
            Assert.True(got.RumbleAudio.Enabled);
            Assert.True(got.KeepAwakeEnabled);
            Assert.Equal("LeftThumbX", got.KeepAwakeAxis);
        }

        /// <summary>Positive control for the gate: on a same-layout paste the
        /// SOCD really does cross, so the assertion above is about the gate
        /// rather than about SOCD never crossing at all.</summary>
        [Fact]
        public void Apply_SameLayout_CarriesTheSocd()
        {
            using var _s = Seed(Authored());
            string json = InputService.BuildSlotSetExtrasJson(Slot);

            var dst = Blank();
            dst.SocdMode = "Off";
            Reseed(dst);

            InputService.ApplySlotSetExtrasJson(Slot, json, sameLayout: true);

            Assert.Equal("Neutral", SettingsManager.SlotMappingSets[Slot].SocdMode);
            Assert.Equal("DPadLeft|DPadRight", SettingsManager.SlotMappingSets[Slot].SocdPairs);
        }

        // ── the payload crosses the clipboard envelope ──────────────────────

        /// <summary>The field has to survive PadSetting's JSON envelope, which
        /// carries it as an opaque string under its own key. A build and apply
        /// that agree in process while the envelope drops the field would be
        /// the exact shape of the defect this fixes.</summary>
        [Fact]
        public void SlotSetExtras_SurvivesThePadSettingJsonEnvelope()
        {
            using var _s = Seed(Authored());
            var ps = new PadSetting { SlotSetExtrasJson = InputService.BuildSlotSetExtrasJson(Slot) };
            Assert.False(string.IsNullOrEmpty(ps.SlotSetExtrasJson));

            string wire = ps.ToJson(Engine.VirtualControllerType.Xbox, false);
            var back = PadSetting.FromJson(wire, out _, out _);

            Assert.NotNull(back);
            Assert.Equal(ps.SlotSetExtrasJson, back.SlotSetExtrasJson);

            Reseed(Blank());
            InputService.ApplySlotSetExtrasJson(Slot, back.SlotSetExtrasJson, sameLayout: true);
            Assert.True(SettingsManager.SlotMappingSets[Slot].KeepAwakeEnabled);
        }

        // ── the renderer hears about the new config ─────────────────────

        /// <summary>Source-text lock, because RumbleAudioService is a static
        /// WASAPI service with no in-process seam. ReloadRumbleAudio is a view
        /// refresh; the RENDERER snapshots sets[slot].RumbleAudio by reference
        /// on its own cadence, and every other path that swaps that reference
        /// (the card's edits, the profile apply) kicks a reconcile. Without
        /// this the paste rendered the destination's old endpoint, gain and
        /// voices for up to five seconds after the new ones were installed.
        /// The kick must sit in the paste tail AFTER the apply and the card
        /// reload, not before, or it reconciles the old reference.</summary>
        [Fact]
        public void Paste_KicksTheShakerRendererAfterInstallingTheConfig()
        {
            string src = File.ReadAllText(AuditDelta20260823Tests.FindRepoFile(
                Path.Combine("PadForge.App", "MainWindow.xaml.cs")));
            int paste = src.IndexOf("private void OnPasteSettings", StringComparison.Ordinal);
            Assert.True(paste > 0, "OnPasteSettings not found; this lock needs re-anchoring");
            int pasteEnd = src.IndexOf("private void OnCopyFrom", paste, StringComparison.Ordinal);
            string body = src.Substring(paste, pasteEnd - paste);

            int rows = body.IndexOf("InputService.ApplySlotRowsFromClipboard(padVm.PadIndex", StringComparison.Ordinal);
            int apply = body.IndexOf("ApplySlotSetExtrasJson(padVm.PadIndex", StringComparison.Ordinal);
            int reload = body.IndexOf("padVm.ReloadRumbleAudio()", StringComparison.Ordinal);
            int kick = body.IndexOf("RumbleAudioService.RequestReconcile()", StringComparison.Ordinal);
            Assert.True(apply > 0, "positive control: the extras apply is in the paste");
            Assert.True(rows > 0 && rows < apply, "whole-slot rows must be applied before their companion settings");
            Assert.True(kick > 0, "the paste must kick the shaker renderer");
            Assert.True(kick > apply, "the kick must follow the apply, or it reconciles the old reference");
            Assert.True(kick > reload, "the kick follows the card reload, the same tail the others sit in");
        }

        /// <summary>Copy From puts another slot's shaker settings here too, by
        /// either of its two ways, and the renderer hears of them at once and
        /// not on its next 5 s pass. A copy from a device of this same slot
        /// moves none, so the call stands under the condition of the
        /// two.</summary>
        [Fact]
        public void CopyFrom_KicksTheShakerRendererAfterInstallingTheConfig()
        {
            string src = File.ReadAllText(AuditDelta20260823Tests.FindRepoFile(
                Path.Combine("PadForge.App", "MainWindow.xaml.cs")));
            int copy = src.IndexOf("private void OnCopyFrom", StringComparison.Ordinal);
            Assert.True(copy > 0, "OnCopyFrom not found");
            int copyEnd = src.IndexOf("internal static void ApplyCopyFromSettings", copy, StringComparison.Ordinal);
            Assert.True(copyEnd > copy, "the end of OnCopyFrom not found");
            string body = src.Substring(copy, copyEnd - copy);

            int whole = body.IndexOf("InputService.ReplaceSlotMappingSet(padVm.PadIndex", StringComparison.Ordinal);
            int translated = body.IndexOf("InputService.TranslateSlotMappingSet(padVm.PadIndex", StringComparison.Ordinal);
            int reload = body.IndexOf("padVm.ReloadRumbleAudio()", StringComparison.Ordinal);
            var kick = System.Text.RegularExpressions.Regex.Match(body,
                @"\bif \(otherSlot\)\s+PadForge\.Common\.Input\.RumbleAudioService\.RequestReconcile\(\);");
            Assert.True(whole > 0 && translated > whole, "the two ways a slot is copied moved");
            Assert.True(reload > translated, "the card reload must follow the copy");
            Assert.True(kick.Success && kick.Index > reload,
                "Copy From from another controller must kick the shaker renderer after the copy");
        }

        // ── malformed input is inert ────────────────────────────────────────

        [Fact]
        public void Apply_MalformedPayload_LeavesTheDestinationAlone()
        {
            var dst = Authored();
            using var _s = Seed(dst);
            InputService.ApplySlotSetExtrasJson(Slot, "{ not json", sameLayout: true);

            var got = SettingsManager.SlotMappingSets[Slot];
            Assert.Equal("Neutral", got.SocdMode);
            Assert.True(got.KeepAwakeEnabled);
            Assert.NotNull(got.RumbleAudio);
        }

        [Fact]
        public void Apply_EmptyPayload_LeavesTheDestinationAlone()
        {
            using var _s = Seed(Authored());
            InputService.ApplySlotSetExtrasJson(Slot, null, sameLayout: true);
            Assert.True(SettingsManager.SlotMappingSets[Slot].KeepAwakeEnabled);
        }
    }
}
