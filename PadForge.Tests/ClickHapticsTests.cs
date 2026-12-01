using System.IO;
using System.Xml.Serialization;
using PadForge.Engine.Data;
using PadForge.Engine.Touchpad;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>
    /// #622 click haptics: the press and release debounce
    /// (SteamlessController 0feaf61 ControllerManager.cpp:256-269, 2 frames
    /// for a press and 4 for a release at 250 Hz, held here as 8 and 16 ms)
    /// and the settings legs.
    /// </summary>
    public class ClickHapticsTests
    {
        // ─── Debounce ─────────────────────────────────────────────────

        [Fact]
        public void Confirm_Times_AreSteamlessControllersFrames()
        {
            Assert.Equal(8, ClickHapticsEvaluator.PressConfirmMs);    // 2 frames at 250 Hz
            Assert.Equal(16, ClickHapticsEvaluator.ReleaseConfirmMs); // 4 frames at 250 Hz
        }

        [Fact]
        public void FirstReading_OnlySeeds_SoAPadHeldAtStartupStaysSilent()
        {
            var st = new ClickHapticsState();
            Assert.Equal(ClickHapticsEdge.None, ClickHapticsEvaluator.Update(st, true, 0));
            for (long t = 1; t <= 100; t++)
                Assert.Equal(ClickHapticsEdge.None, ClickHapticsEvaluator.Update(st, true, t));

            // Its release is the first click it plays.
            Assert.Equal(ClickHapticsEdge.None, ClickHapticsEvaluator.Update(st, false, 200));
            Assert.Equal(ClickHapticsEdge.Release, ClickHapticsEvaluator.Update(st, false, 216));
        }

        [Fact]
        public void Press_ClicksOnceItHasHeld8ms()
        {
            var st = new ClickHapticsState();
            ClickHapticsEvaluator.Update(st, false, 0); // seed
            Assert.Equal(ClickHapticsEdge.None, ClickHapticsEvaluator.Update(st, true, 10));
            Assert.Equal(ClickHapticsEdge.None, ClickHapticsEvaluator.Update(st, true, 17));
            Assert.Equal(ClickHapticsEdge.Press, ClickHapticsEvaluator.Update(st, true, 18));

            // One click per press, however long it is held.
            for (long t = 19; t < 500; t++)
                Assert.Equal(ClickHapticsEdge.None, ClickHapticsEvaluator.Update(st, true, t));
        }

        [Fact]
        public void Release_ClicksOnceItHasHeld16ms()
        {
            var st = new ClickHapticsState();
            ClickHapticsEvaluator.Update(st, false, 0);
            ClickHapticsEvaluator.Update(st, true, 10);
            Assert.Equal(ClickHapticsEdge.Press, ClickHapticsEvaluator.Update(st, true, 18));

            Assert.Equal(ClickHapticsEdge.None, ClickHapticsEvaluator.Update(st, false, 100));
            Assert.Equal(ClickHapticsEdge.None, ClickHapticsEvaluator.Update(st, false, 115));
            Assert.Equal(ClickHapticsEdge.Release, ClickHapticsEvaluator.Update(st, false, 116));
            Assert.Equal(ClickHapticsEdge.None, ClickHapticsEvaluator.Update(st, false, 117));
        }

        [Fact]
        public void Chatter_ShorterThanTheConfirm_NeverClicks()
        {
            var st = new ClickHapticsState();
            ClickHapticsEvaluator.Update(st, false, 0);

            // A 5 ms blip on the way down is not a press.
            Assert.Equal(ClickHapticsEdge.None, ClickHapticsEvaluator.Update(st, true, 10));
            Assert.Equal(ClickHapticsEdge.None, ClickHapticsEvaluator.Update(st, false, 15));
            // The real press starts its own wait.
            Assert.Equal(ClickHapticsEdge.None, ClickHapticsEvaluator.Update(st, true, 20));
            Assert.Equal(ClickHapticsEdge.None, ClickHapticsEvaluator.Update(st, true, 27));
            Assert.Equal(ClickHapticsEdge.Press, ClickHapticsEvaluator.Update(st, true, 28));

            // A 10 ms dip while held is not a release: SteamlessController
            // measured real gaps at 18 frames, 72 ms.
            Assert.Equal(ClickHapticsEdge.None, ClickHapticsEvaluator.Update(st, false, 100));
            Assert.Equal(ClickHapticsEdge.None, ClickHapticsEvaluator.Update(st, true, 110));
            Assert.Equal(ClickHapticsEdge.None, ClickHapticsEvaluator.Update(st, false, 111));
            Assert.Equal(ClickHapticsEdge.None, ClickHapticsEvaluator.Update(st, false, 126));
            Assert.Equal(ClickHapticsEdge.Release, ClickHapticsEvaluator.Update(st, false, 127));
        }

        [Fact]
        public void RapidTaps_EachClickTwice()
        {
            // Taps 40 ms down and 40 ms up, well inside a thumb's pace. The
            // run ends 20 ms into the last gap, past its 16 ms confirm.
            var st = new ClickHapticsState();
            ClickHapticsEvaluator.Update(st, false, 0);
            int presses = 0, releases = 0;
            for (long t = 1; t <= 820; t++)
            {
                bool down = (t / 40) % 2 == 1;
                var edge = ClickHapticsEvaluator.Update(st, down, t);
                if (edge == ClickHapticsEdge.Press) presses++;
                if (edge == ClickHapticsEdge.Release) releases++;
            }
            Assert.Equal(10, presses);
            Assert.Equal(10, releases);
        }

        [Fact]
        public void NullState_IsIgnored()
        {
            Assert.Equal(ClickHapticsEdge.None, ClickHapticsEvaluator.Update(null, true, 0));
        }

        // ─── Settings legs ────────────────────────────────────────────

        [Fact]
        public void Defaults_AreOff_AtMediumIntensity()
        {
            var s = TouchpadGestureSettings.Default();
            Assert.False(s.EnableClickHaptics);
            Assert.Equal(0.5f, s.ClickHapticsIntensity);
            Assert.False(TouchpadGestureSettings.IsConfigured(s));
        }

        [Fact]
        public void EitherField_MarksThePadConfigured()
        {
            Assert.True(TouchpadGestureSettings.IsConfigured(new TouchpadGestureSettings { EnableClickHaptics = true }));
            Assert.True(TouchpadGestureSettings.IsConfigured(new TouchpadGestureSettings { ClickHapticsIntensity = 0.8f }));
        }

        [Fact]
        public void Clone_CopiesClickHapticsFields()
        {
            var s = new TouchpadGestureSettings
            {
                EnableClickHaptics = true,
                ClickHapticsIntensity = 0.7f,
            };
            var c = s.Clone();
            Assert.True(c.EnableClickHaptics);
            Assert.Equal(0.7f, c.ClickHapticsIntensity);
        }

        [Fact]
        public void PadSettingXml_RoundTripsClickHapticsFields()
        {
            var ps = new PadSetting
            {
                TouchpadSettings = new[]
                {
                    new TouchpadSettingsEntry
                    {
                        DeviceGuid = "11111111-2222-3333-4444-555555555555",
                        TouchpadIndex = 1,
                        Settings = new TouchpadGestureSettings
                        {
                            EnableClickHaptics = true,
                            ClickHapticsIntensity = 0.3f,
                        },
                    },
                },
            };

            var ser = new XmlSerializer(typeof(PadSetting));
            using var sw = new StringWriter();
            ser.Serialize(sw, ps);
            using var sr = new StringReader(sw.ToString());
            var back = (PadSetting)ser.Deserialize(sr);

            var entry = Assert.Single(back.TouchpadSettings);
            Assert.Equal(1, entry.TouchpadIndex);
            Assert.True(entry.Settings.EnableClickHaptics);
            Assert.Equal(0.3f, entry.Settings.ClickHapticsIntensity);
        }

        [Fact]
        public void PadSettingXml_WithoutTheFields_LoadsTheDefaults()
        {
            // A profile saved before #622 has neither attribute.
            var ps = new PadSetting
            {
                TouchpadSettings = new[]
                {
                    new TouchpadSettingsEntry
                    {
                        DeviceGuid = "11111111-2222-3333-4444-555555555555",
                        TouchpadIndex = 0,
                        Settings = new TouchpadGestureSettings { EnableSwipeHaptics = true },
                    },
                },
            };
            var ser = new XmlSerializer(typeof(PadSetting));
            using var sw = new StringWriter();
            ser.Serialize(sw, ps);
            string xml = sw.ToString()
                .Replace(" EnableClickHaptics=\"false\"", "")
                .Replace(" ClickHapticsIntensity=\"0.5\"", "");
            Assert.DoesNotContain("ClickHaptics", xml);

            using var sr = new StringReader(xml);
            var entry = Assert.Single(((PadSetting)ser.Deserialize(sr)).TouchpadSettings);
            Assert.True(entry.Settings.EnableSwipeHaptics);
            Assert.False(entry.Settings.EnableClickHaptics);
            Assert.Equal(0.5f, entry.Settings.ClickHapticsIntensity);
        }

        [Fact]
        public void ContentHash_ReflectsClickHapticsFields()
        {
            // The SaveToFile dedup-by-checksum trap: two PadSettings that
            // differ only in a per-pad toggle must hash differently or the
            // second one's toggle silently drops on save.
            static PadSetting Make(bool enabled, float intensity) => new PadSetting
            {
                TouchpadSettings = new[]
                {
                    new TouchpadSettingsEntry
                    {
                        DeviceGuid = "11111111-2222-3333-4444-555555555555",
                        TouchpadIndex = 0,
                        Settings = new TouchpadGestureSettings
                        {
                            EnableClickHaptics = enabled,
                            ClickHapticsIntensity = intensity,
                        },
                    },
                },
            };

            string baseline = Make(false, 0.5f).ComputeChecksum();
            Assert.NotEqual(baseline, Make(true, 0.5f).ComputeChecksum());
            Assert.NotEqual(baseline, Make(false, 0.9f).ComputeChecksum());
            Assert.Equal(baseline, Make(false, 0.5f).ComputeChecksum());
        }
    }
}
