using System;
using System.Linq;
using System.Reflection;
using PadForge.Engine.Touchpad;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>
    /// EVERY touchpad setting resolves per (device, pad).
    ///
    /// <para>The first cut split only the pointer region and left the engine's
    /// providers resolving per device, so swipe haptics kept behaving
    /// device-wide while its card sat on a per-pad tab: the UI stored the
    /// toggle on the selected pad and the engine read whichever entry won
    /// across the device. The gesture snapshot went as far as destructuring
    /// its key as <c>(slotIndex, deviceGuid, _)</c>, discarding the pad
    /// outright.</para>
    ///
    /// <para>These tests are deliberately field-agnostic. A future setting
    /// added to the class is covered without anyone remembering to extend
    /// them.</para>
    /// </summary>
    public class TouchpadPerPadResolutionTests
    {
        private const string Dev = "per-pad-resolution-dev";

        private static TouchpadSettingsEntry Entry(int pad, Action<TouchpadGestureSettings> tune)
        {
            var s = TouchpadGestureSettings.Default();
            // Match what the push writes: a persisted entry is always
            // post-repair. Leaving schema 0 here would arm the one-time
            // authored-but-default repair inside the resolver and test a
            // state production never persists.
            s.RegionSchema = 1;
            tune(s);
            return new TouchpadSettingsEntry { DeviceGuid = Dev, TouchpadIndex = pad, Settings = s };
        }

        [Fact]
        public void SwipeHapticsResolvePerPad()
        {
            // The reported symptom, pinned directly.
            var entries = new[]
            {
                Entry(0, s => { s.EnableSwipeHaptics = false; s.SwipeHapticsIntensity = 0.10f; }),
                Entry(1, s => { s.EnableSwipeHaptics = true;  s.SwipeHapticsIntensity = 0.90f; }),
            };

            var p0 = TouchpadGestureSettings.ResolveForPad(entries, Dev, 0);
            var p1 = TouchpadGestureSettings.ResolveForPad(entries, Dev, 1);

            Assert.False(p0.EnableSwipeHaptics);
            Assert.True(p1.EnableSwipeHaptics);
            Assert.Equal(0.10f, p0.SwipeHapticsIntensity);
            Assert.Equal(0.90f, p1.SwipeHapticsIntensity);
        }

        [Fact]
        public void EverySettingOnTheClassResolvesPerPad()
        {
            // Field-agnostic closure. Perturb one pad's entry field by field
            // and require the OTHER pad to keep its own value, so a setting
            // added later is covered without editing this test.
            var props = typeof(TouchpadGestureSettings)
                .GetProperties(BindingFlags.Public | BindingFlags.Instance)
                .Where(p => p.CanRead && p.CanWrite)
                .Where(p => p.GetCustomAttributes(typeof(System.Xml.Serialization.XmlAttributeAttribute), false).Any())
                // Deserialize-only legacy shims alias other fields on purpose.
                .Where(p => !p.Name.StartsWith("PointerStretch", StringComparison.Ordinal))
                .ToList();
            Assert.True(props.Count >= 40, $"only {props.Count} persisted settings found");

            foreach (var p in props)
            {
                var e0 = Entry(0, _ => { });
                var e1 = Entry(1, _ => { });
                object baseline = p.GetValue(e0.Settings);
                object perturbed = Perturb(p, baseline);
                if (perturbed == null) continue;      // type we cannot vary
                p.SetValue(e1.Settings, perturbed);

                var entries = new[] { e0, e1 };
                var got0 = p.GetValue(TouchpadGestureSettings.ResolveForPad(entries, Dev, 0));
                var got1 = p.GetValue(TouchpadGestureSettings.ResolveForPad(entries, Dev, 1));

                Assert.True(Equals(got1, perturbed),
                    $"{p.Name}: pad 1 did not read its own value");
                Assert.True(Equals(got0, baseline),
                    $"{p.Name}: pad 0 read pad 1's value, so this setting is NOT per pad");
            }
        }

        private static object Perturb(PropertyInfo p, object baseline)
        {
            if (p.PropertyType == typeof(bool)) return !(bool)baseline;
            if (p.PropertyType == typeof(float)) return (float)baseline + 0.37f;
            if (p.PropertyType == typeof(int)) return (int)baseline + 7;
            if (p.PropertyType == typeof(string)) return (baseline as string ?? "") + "-x";
            return null;
        }

        [Fact]
        public void PositiveControl_TheTwoPadsAreDistinctEntries()
        {
            // Without this the sweep could pass on a resolver that returned a
            // fresh Default() for both pads, where nothing ever matches.
            var entries = new[]
            {
                Entry(0, s => s.CooldownMs = 111),
                Entry(1, s => s.CooldownMs = 222),
            };
            Assert.Equal(111, TouchpadGestureSettings.ResolveForPad(entries, Dev, 0).CooldownMs);
            Assert.Equal(222, TouchpadGestureSettings.ResolveForPad(entries, Dev, 1).CooldownMs);
        }

        /// <summary>The reported case (2026-12-01): a Steam Controller 2026
        /// with Click Haptics and Swipe Haptics turned on for the selected pad
        /// clicked and ticked on both, because a pad with no entry of its own
        /// borrowed the device's first one. A pad with no entry reads the
        /// defaults.</summary>
        [Fact]
        public void APadWithNoEntryOfItsOwn_ReadsTheDefaults_NeverAnotherPads()
        {
            foreach (int own in new[] { 0, 1 })
            {
                var entries = new[] { Entry(own, s => { s.EnableClickHaptics = true; s.EnableSwipeHaptics = true; }) };
                int other = 1 - own;
                Assert.True(TouchpadGestureSettings.ResolveForPad(entries, Dev, own).EnableClickHaptics);
                Assert.True(TouchpadGestureSettings.ResolveForPad(entries, Dev, own).EnableSwipeHaptics);
                Assert.Null(TouchpadGestureSettings.ResolveEntryForPad(entries, Dev, other));
                Assert.False(TouchpadGestureSettings.ResolveForPad(entries, Dev, other).EnableClickHaptics);
                Assert.False(TouchpadGestureSettings.ResolveForPad(entries, Dev, other).EnableSwipeHaptics);
            }
        }

        /// <summary>The same for every setting on the class: a value set on
        /// one pad never reaches a pad that has no entry, so a setting added
        /// later is covered without editing this test.</summary>
        [Fact]
        public void EverySettingOfOnePad_StaysOffAPadWithNoEntry()
        {
            var props = typeof(TouchpadGestureSettings)
                .GetProperties(BindingFlags.Public | BindingFlags.Instance)
                .Where(p => p.CanRead && p.CanWrite)
                .Where(p => p.GetCustomAttributes(typeof(System.Xml.Serialization.XmlAttributeAttribute), false).Any())
                .Where(p => !p.Name.StartsWith("PointerStretch", StringComparison.Ordinal))
                .ToList();
            Assert.True(props.Count >= 40, $"only {props.Count} persisted settings found");

            var defaults = TouchpadGestureSettings.Default();
            foreach (var p in props)
            {
                var e0 = Entry(0, _ => { });
                object perturbed = Perturb(p, p.GetValue(e0.Settings));
                if (perturbed == null) continue;
                p.SetValue(e0.Settings, perturbed);

                var got1 = p.GetValue(TouchpadGestureSettings.ResolveForPad(new[] { e0 }, Dev, 1));
                Assert.True(Equals(got1, p.GetValue(defaults)),
                    $"{p.Name}: pad 1 read pad 0's value with no entry of its own");
            }
        }

        [Fact]
        public void ADeliberateFullScreenResetSurvivesTheResolver()
        {
            // Caught by the suite during this audit. Moving the one-time
            // authored-but-default repair INTO the resolver made it fire on
            // freshly authored entries, because a new entry starts at schema
            // 0. That cleared a user's deliberate reset to full screen, which
            // is the precise bug PointerRegionAuthored exists to prevent.
            // The push stamps schema 1, so only pre-schema XML is repaired.
            var authored = Entry(0, s =>
            {
                s.PointerRegionAuthored = true;   // identity region on purpose
            });

            var got = TouchpadGestureSettings.ResolveEntryForPad(
                new[] { authored }, Dev, 0);

            Assert.True(got.Settings.PointerRegionAuthored,
                "the resolver's repair cleared a deliberately authored full-screen region");
        }

        [Fact]
        public void APreSchemaPoisonedEntryIsStillRepaired()
        {
            // The other half of the pair. Without it the test above could be
            // satisfied by deleting the repair entirely.
            var poisoned = new TouchpadSettingsEntry
            {
                DeviceGuid = Dev,
                TouchpadIndex = 0,
                Settings = new TouchpadGestureSettings
                {
                    PointerRegionAuthored = true,
                    RegionSchema = 0,            // pre-schema XML
                },
            };

            var got = TouchpadGestureSettings.ResolveEntryForPad(
                new[] { poisoned }, Dev, 0);

            Assert.False(got.Settings.PointerRegionAuthored);
            Assert.Equal(1, got.Settings.RegionSchema);
        }

    }
}
