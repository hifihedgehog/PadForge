using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Xml.Serialization;
using PadForge.Common.Input;
using PadForge.Common.Input.Peripherals;
using PadForge.Resources.Strings;
using PadForge.Services;
using PadForge.ViewModels;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>Keep the Game's Color (#629), the rules: the lengths, which
    /// one counts for a device as it is lit now, and when a hold is over.
    /// Then the setting in the settings file, in a copy and in its
    /// reset.</summary>
    public class GameColorHoldTests
    {
        private const int Close = GameColorHold.UntilGameCloses;

        [Fact]
        public void TheLengthsRunFromOneSecondToAnHour_WithTheGamesCloseLast()
        {
            Assert.Equal(new[] { 1, 2, 5, 10, 15, 30, 60, 120, 300, 600, 900, 1800, 3600, Close }, GameColorHold.Steps.ToArray());
            Assert.Equal(GameColorHold.ShortestMs, GameColorHold.Steps[0] * 1000L);
            // Each has a bit of its own in a slot's set.
            Assert.Equal(GameColorHold.Steps.Length, GameColorHold.Steps.ToArray().Select(GameColorHold.SetOf).Distinct().Count());

            // Nobody's choice is the fifteen seconds the rest of a game's
            // claim lives.
            Assert.Equal(15_000, GameLightbarCapture.LapseMs);
            Assert.False(UserEffectsDispatcher.ExternalClaimHasLapsed(1000, 1000 + GameLightbarCapture.LapseMs - 1));
            Assert.True(UserEffectsDispatcher.ExternalClaimHasLapsed(1000, 1000 + GameLightbarCapture.LapseMs));
        }

        [Theory]
        [InlineData(15, 15)]
        [InlineData(900, 900)]
        [InlineData(0, 1)]
        [InlineData(3, 2)]
        [InlineData(20, 15)]
        [InlineData(100, 120)]
        [InlineData(5000, 3600)]
        [InlineData(int.MaxValue, 3600)]
        [InlineData(-1, Close)]
        [InlineData(-30, Close)]
        [InlineData(int.MinValue, Close)]
        public void ANumberFromAnEditedFile_BecomesTheNearestLength(int given, int kept)
        {
            Assert.Equal(kept, GameColorHold.Snap(given));
            Assert.Equal(kept, new DeviceSlotConfig { GameColorHoldSeconds = given }.GameColorHoldSeconds);
        }

        /// <summary>Any mode but Player Number, and Input Reactive over it,
        /// brings the device's own lighting back after a write's grace. The
        /// choice says nothing there, so it does not count.</summary>
        [Fact]
        public void TheChoiceCounts_AtPlayerNumberWithInputReactiveOff()
        {
            var cfg = new DeviceSlotConfig { GameColorHoldSeconds = 900 };
            foreach (var mode in Enum.GetValues<LightbarMode>())
            {
                cfg.LightbarMode = mode;
                Assert.Equal(mode == LightbarMode.PlayerNumber ? 900 : 15, GameColorHold.SecondsFor(cfg));
            }
            cfg.LightbarMode = LightbarMode.PlayerNumber;
            cfg.InputReactiveMode = InputReactiveMode.Fixed;
            Assert.Equal(15, GameColorHold.SecondsFor(cfg));
            cfg.InputReactiveMode = InputReactiveMode.Off;
            Assert.Equal(900, GameColorHold.SecondsFor(cfg));
            Assert.Equal(15, GameColorHold.SecondsFor(null));
        }

        [Fact]
        public void ASlotsSet_HasTheLengthOfEachOfItsDevices()
        {
            var second = new DeviceSlotConfig { GameColorHoldSeconds = 1 };
            var close = new DeviceSlotConfig { GameColorHoldSeconds = Close };
            var rainbow = new DeviceSlotConfig { GameColorHoldSeconds = 3600, LightbarMode = LightbarMode.Rainbow };
            var configs = new Dictionary<Guid, DeviceSlotConfig> { [Guid.NewGuid()] = close, [Guid.NewGuid()] = rainbow };

            int set = GameColorHold.SetOf(second, configs);
            Assert.Equal(GameColorHold.SetOf(1) | GameColorHold.SetOf(Close) | GameColorHold.SetOf(15), set);
            Assert.True(GameColorHold.OutlastsDefault(set));

            // Up to the default nobody has to know which program the game is.
            Assert.False(GameColorHold.OutlastsDefault(GameColorHold.SetOf(second, null)));
            Assert.False(GameColorHold.OutlastsDefault(GameColorHold.DefaultSet));
            Assert.True(GameColorHold.OutlastsDefault(GameColorHold.SetOf(30)));
            Assert.Equal(GameColorHold.DefaultSet, GameColorHold.SetOf(null, null));
        }

        /// <summary>The first silence as long as the hold ends it. Output of
        /// any kind before then starts the count over, output after it brings
        /// nothing back, and only another write starts the next
        /// hold.</summary>
        [Fact]
        public void AHoldEndsAtTheFirstSilenceOfItsLength_ForGood()
        {
            foreach (int step in GameColorHold.Steps)
            {
                if (step == Close) continue;
                long length = step * 1000L, wrote = 1_000_000;
                var quiet = new GameQuiet();
                quiet.Wrote(wrote);
                Assert.False(GameColorHold.Over(step, quiet, wrote + length - 1, false));
                Assert.True(GameColorHold.Over(step, quiet, wrote + length, false));
                Assert.True(GameColorHold.Over(step, quiet, wrote + length, true), "a length ends beside a running game too");

                long output = wrote + length - 1;
                quiet.Output(output, false);
                Assert.False(GameColorHold.Over(step, quiet, output + length - 1, false));
                quiet.Output(output + length, false);
                Assert.True(GameColorHold.Over(step, quiet, output + length, false), "a silence that ended it stays");

                quiet.Wrote(output + length + 5);
                Assert.False(GameColorHold.Over(step, quiet, output + length + 5, false));
            }
        }

        /// <summary>Until the Game Closes has no end while the game is known
        /// to run, and the default's rule without a known game, over the
        /// silences without one.</summary>
        [Fact]
        public void UntilTheGameCloses_LastsWhileTheGameRuns_AndTheDefaultWithoutAKnownOne()
        {
            var quiet = new GameQuiet();
            quiet.Wrote(1000);
            Assert.False(GameColorHold.Over(Close, quiet, 1000 + 10 * 3_600_000L, true));

            Assert.False(GameColorHold.Over(Close, quiet, 1000 + 14_999, false));
            Assert.True(GameColorHold.Over(Close, quiet, 1000 + 15_000, false));

            // A minute's silence of the running game, then its close: the
            // fifteen seconds count from its last output.
            quiet.Output(61_000, gameRan: true);
            Assert.False(GameColorHold.Over(Close, quiet, 61_000 + 14_999, false));
            Assert.True(GameColorHold.Over(Close, quiet, 61_000 + 15_000, false));

            // A silence with no known game ended it, so a program seen later
            // does not bring it back.
            quiet.Output(76_000, gameRan: false);
            Assert.True(GameColorHold.Over(Close, quiet, 76_000, true));
        }

        /// <summary>The row's tooltip says what Until the Game Closes does
        /// when the game closes: the lighting stays for as long as the
        /// program runs, and for the default's seconds after the last output
        /// at least.</summary>
        [Fact]
        public void TheTooltip_SaysHowLongTheLightingStaysAfterTheGameClosed()
        {
            var quiet = new GameQuiet();
            quiet.Wrote(1000);
            quiet.Output(61_000, gameRan: true);
            long end = 61_000 + GameColorHold.DefaultSeconds * 1000L;
            Assert.False(GameColorHold.Over(Close, quiet, end - 1, gameRuns: false));
            Assert.True(GameColorHold.Over(Close, quiet, end, gameRuns: false));
            Assert.False(GameColorHold.Over(Close, quiet, end, gameRuns: true));

            foreach (string file in new[] { "Strings.resx", "Strings.en-GB.resx" })
            {
                string tip = LocaleFiles.Read(file)["Pad_Lighting_GameColorHold_Tooltip"];
                Assert.Contains("for as long as the game\u2019s program runs", tip);
                Assert.Contains($"for at least {GameColorHold.DefaultSeconds} seconds after the game\u2019s last output", tip);
                Assert.DoesNotContain("until the game\u2019s program ends", tip);
            }
        }

        [Fact]
        public void WithNoWriteKnown_AndOnceEnded_EveryHoldIsOver()
        {
            var never = new GameQuiet();
            var ended = new GameQuiet();
            ended.Wrote(1000);
            ended.End();
            var forgotten = new GameQuiet();
            forgotten.Wrote(1000);
            forgotten.Forget();
            // Output is not a write.
            never.Output(1000, true);
            foreach (int step in GameColorHold.Steps)
                foreach (bool runs in new[] { false, true })
                {
                    Assert.True(GameColorHold.Over(step, never, 1000, runs));
                    Assert.True(GameColorHold.Over(step, ended, 1000, runs));
                    Assert.True(GameColorHold.Over(step, forgotten, 1000, runs));
                }
            ended.Wrote(2000);
            Assert.False(GameColorHold.Over(1, ended, 2000, false));
        }

        [Fact]
        public void ASetCountsTheHoldsStillOpen_AndNamesTheNextEnd()
        {
            int set = GameColorHold.SetOf(1) | GameColorHold.SetOf(15) | GameColorHold.SetOf(900) | GameColorHold.SetOf(Close);
            var quiet = new GameQuiet();
            quiet.Wrote(1000);

            Assert.Equal(4, GameColorHold.LeftCount(set, quiet, 1000, true));
            Assert.False(GameColorHold.AnyOver(set, quiet, 1000, true));
            Assert.Equal(2000, GameColorHold.NextEnd(set, quiet, 1000, true));

            Assert.Equal(3, GameColorHold.LeftCount(set, quiet, 2000, true));
            Assert.True(GameColorHold.AnyOver(set, quiet, 2000, true));
            Assert.Equal(16_000, GameColorHold.NextEnd(set, quiet, 2000, true));

            Assert.Equal(2, GameColorHold.LeftCount(set, quiet, 16_000, true));
            Assert.Equal(901_000, GameColorHold.NextEnd(set, quiet, 16_000, true));
            Assert.Equal(1, GameColorHold.LeftCount(set, quiet, 16_000, false));

            Assert.False(GameColorHold.AllOver(set, quiet, 900_999, false));
            Assert.True(GameColorHold.AllOver(set, quiet, 901_000, false));
            Assert.Equal(long.MaxValue, GameColorHold.NextEnd(set, quiet, 901_000, false));

            // A running game's close comes by no clock.
            Assert.Equal(long.MaxValue, GameColorHold.NextEnd(GameColorHold.SetOf(Close), quiet, 1000, true));
            Assert.Equal(16_000, GameColorHold.NextEnd(GameColorHold.SetOf(Close), quiet, 1000, false));
        }

        /// <summary>A game's color reaches a DualSense or DualShock 4 through
        /// a virtual DualSense alone, whose output is repeated on the slot's
        /// pads, and a lit mouse, keyboard or lighting device through every
        /// virtual controller whose output carries a light. Over every preset
        /// there is.</summary>
        [Fact]
        public void AGamesColorReaches_ByTheVirtualController()
        {
            // The list is read once. A test beside this one may load the
            // catalog anew, and its profiles are other objects then.
            var all = HMaestroProfileCatalog.AllProfiles;
            var lit = all.Where(p => GameColorHold.Reaches(p, sonyPad: false, litDevice: true)).ToList();
            var pads = all.Where(p => GameColorHold.Reaches(p, sonyPad: true, litDevice: false)).ToList();
            Assert.All(all, p => Assert.False(GameColorHold.Reaches(p, false, false)));

            Assert.Equal(all.Where(p => p.VendorId == 0x054C && p.ProductId is 0x0CE6 or 0x0DF2).Select(p => p.Id),
                pads.Select(p => p.Id));
            Assert.Contains(pads, p => p.Id == "dualsense");
            Assert.Contains(pads, p => p.Id == "dualsense-bt-full");
            Assert.All(pads, p => Assert.Contains(p, lit));

            foreach (string id in new[] { "dualshock-4-v1", "dualshock-4-v2", "dualshock-4-v2-bt" })
            {
                Assert.Contains(lit, p => p.Id == id);
                Assert.DoesNotContain(pads, p => p.Id == id);
            }
            // The PS3 pad has player lights and no color, and Xbox neither.
            Assert.DoesNotContain(lit, p => p.Id is "dualshock-3" or "xbox-360-wired");
            Assert.All(lit, p => Assert.True(p.VendorId == 0x054C && p.ProductId is not 0x0268, p.Id));
            Assert.False(GameColorHold.Reaches(null, true, true));
        }

        /// <summary>A DualShock 4's report sets its bar every time, so it
        /// carries the color the pad keeps. Under lighting of the pad's own
        /// that color is not in it, and what the game writes now is in it
        /// either way.</summary>
        [Fact]
        public void ADualShock4sReport_CarriesTheKeptColor_AtPlayerNumberAlone()
        {
            byte[] kept = { 0x11, 0x22, 0x33 }, now = { 0x44, 0x55, 0x66 };
            byte[] Bar(DeviceSlotConfig cfg, byte[] fresh)
            {
                var game = new UserEffectsDispatcher.ExternalSubsystemOverrides { LightbarRgb = fresh, LastLightbarRgb = kept };
                return (byte[])Ds4EffectSynthesizer.BuildFields(cfg, 0f, 0, 0, 0, 0f, 0, 0,
                    overrides: game, playerNumber: 1)["lightbar"];
            }
            var player = new DeviceSlotConfig();
            var own = new DeviceSlotConfig
            {
                LightbarMode = LightbarMode.Static, LightbarRed = 5, LightbarGreen = 6, LightbarBlue = 7,
            };

            Assert.Equal(kept, Bar(player, null));
            Assert.Equal(new byte[] { 5, 6, 7 }, Bar(own, null));
            Assert.Equal(now, Bar(player, now));
            Assert.Equal(now, Bar(own, now));
        }

        // ── The setting ──

        private static string Written(DeviceSlotConfig cfg, out DeviceSlotConfigData back)
        {
            var ser = new XmlSerializer(typeof(DeviceSlotConfigData));
            using var text = new StringWriter();
            ser.Serialize(text, SettingsService.BuildDeviceSlotConfigData(cfg, 3, Guid.Empty));
            using var reader = new StringReader(text.ToString());
            back = (DeviceSlotConfigData)ser.Deserialize(reader);
            return text.ToString();
        }

        [Theory]
        [InlineData(1)]
        [InlineData(900)]
        [InlineData(Close)]
        public void TheChoiceSurvivesTheSettingsFile(int seconds)
        {
            Assert.Contains("GameColorHoldSeconds=\"" + seconds + "\"",
                Written(new DeviceSlotConfig { GameColorHoldSeconds = seconds }, out var back));
            var cfg = new DeviceSlotConfig();
            SettingsService.ApplyDeviceSlotConfigData(cfg, back);
            Assert.Equal(seconds, cfg.GameColorHoldSeconds);
        }

        /// <summary>The default is not written, so a file that never used the
        /// setting stays as it was, and a file without it reads as the
        /// default.</summary>
        [Fact]
        public void FifteenSecondsIsTheDefault_AndIsNotWritten()
        {
            Assert.Equal(15, new DeviceSlotConfig().GameColorHoldSeconds);
            Assert.DoesNotContain("GameColorHold", Written(new DeviceSlotConfig(), out var back));
            var cfg = new DeviceSlotConfig { GameColorHoldSeconds = 900 };
            SettingsService.ApplyDeviceSlotConfigData(cfg, back);
            Assert.Equal(15, cfg.GameColorHoldSeconds);
        }

        [Fact]
        public void TheRowsReset_AndTheCardsReset_PutItBack()
        {
            var cfg = new DeviceSlotConfig { GameColorHoldSeconds = 900 };
            cfg.ResetGameColorHoldCommand.Execute(null);
            Assert.Equal(15, cfg.GameColorHoldSeconds);
            cfg.GameColorHoldSeconds = Close;
            cfg.ResetLightbarAllCommand.Execute(null);
            Assert.Equal(15, cfg.GameColorHoldSeconds);
        }

        /// <summary>The lengths a device goes through while a profile is
        /// loaded over its settings, the first and the last included.</summary>
        private static int[] Lengths(DeviceSlotConfig cfg, Action change)
        {
            var lengths = new List<int> { GameColorHold.SecondsFor(cfg) };
            void Note(object sender, System.ComponentModel.PropertyChangedEventArgs e)
            {
                int now = GameColorHold.SecondsFor(cfg);
                if (now != lengths[^1]) lengths.Add(now);
            }
            cfg.PropertyChanged += Note;
            change();
            cfg.PropertyChanged -= Note;
            return lengths.ToArray();
        }

        /// <summary>Each write of a load runs a pass, and a color that one of
        /// them finds over does not come back. So the load passes from the
        /// length before to the one after and through no other.</summary>
        [Fact]
        public void ALoad_PassesThroughNoThirdLength()
        {
            static DeviceSlotConfig Of(LightbarMode mode, InputReactiveMode reactive, int seconds)
                => new() { LightbarMode = mode, InputReactiveMode = reactive, GameColorHoldSeconds = seconds };
            static int[] Load(DeviceSlotConfig onto, DeviceSlotConfig from)
            {
                var data = SettingsService.BuildDeviceSlotConfigData(from, 3, Guid.Empty);
                var lengths = Lengths(onto, () => SettingsService.ApplyDeviceSlotConfigData(onto, data));
                Assert.Equal(from.GameColorHoldSeconds, onto.GameColorHoldSeconds);
                return lengths;
            }
            const InputReactiveMode off = InputReactiveMode.Off, random = InputReactiveMode.Random;
            const LightbarMode player = LightbarMode.PlayerNumber, own = LightbarMode.Static;

            Assert.Equal(new[] { 15, 3600 }, Load(Of(own, off, 1), Of(player, off, 3600)));
            Assert.Equal(new[] { 15, 3600 }, Load(Of(player, random, 1), Of(player, off, 3600)));
            Assert.Equal(new[] { 3600, 15 }, Load(Of(player, off, 3600), Of(own, off, 1)));
            Assert.Equal(new[] { 3600, 15 }, Load(Of(player, off, 3600), Of(player, random, 1)));
            Assert.Equal(new[] { 3600, 60 }, Load(Of(player, off, 3600), Of(player, off, 60)));
            Assert.Equal(new[] { 15 }, Load(Of(own, off, 1), Of(own, random, 3600)));

            var reset = Of(own, off, 1);
            Assert.Equal(new[] { 15 }, Lengths(reset, () => reset.ResetLightbarAllCommand.Execute(null)));
        }

        // ── Who asks for a pass ──

        /// <summary>The four places outside the lights' own code: a profile
        /// switch, a press of Reload on Settings, the PC's wake, and the end
        /// of the virtual controller.</summary>
        [Fact]
        public void TheProfileSwitch_TheReload_TheWake_AndTheControllersEnd_AreWired()
        {
            static string After(string text, string mark)
            {
                int at = text.IndexOf(mark, StringComparison.Ordinal);
                Assert.True(at >= 0, mark);
                return text[at..];
            }

            string service = ExtrasPageTests.RepoText("PadForge.App", "Services", "InputService.cs");
            string apply = After(service, "public void ApplyProfile(ProfileData profile)");
            apply = apply[..apply.IndexOf("private void OnAutoProfileSwitchRequired(", StringComparison.Ordinal)];
            Assert.Contains("UserEffectsDispatcher.RequestFullRefreshAll();", After(apply, "finally { VmMappingsStale = false; }"));

            string reload = After(ExtrasPageTests.RepoText("PadForge.App", "MainWindow.xaml.cs").Replace("\r\n", "\n"),
                "_viewModel.Settings.ReloadRequested += (s, e) =>");
            reload = reload[..reload.IndexOf("\n            };", StringComparison.Ordinal)];
            Assert.Contains("UserEffectsDispatcher.RequestFullRefreshAll();", After(reload, "_settingsService.Reload();"));

            string wake = After(ExtrasPageTests.RepoText("PadForge.App", "App.xaml.cs"), "e.Mode == PowerModes.Resume");
            Assert.Contains("GameLightbarCapture.ArmWatch();", wake);

            string end = After(ExtrasPageTests.RepoText("PadForge.App", "Common", "Input", "HMaestroVirtualController.cs"),
                "public void Disconnect()");
            end = After(end, "_ds5Dispatcher?.Dispose();");
            end = After(end, "_userEffectsDispatcher?.HandBackGameLights(_gameLightbar);");
            end = After(end, "_userEffectsDispatcher?.Dispose();");
            After(end, "GameLightbarCapture.WithdrawEverywhere(_gameLightbar);");
        }

        /// <summary>The choice is made for the default mode, so a config that
        /// sets nothing else still has something for a copy to
        /// carry.</summary>
        [Fact]
        public void TheChoiceAlone_CountsAsConfiguredForACopy()
        {
            Assert.False(SettingsService.IsDeviceConfigConfigured(new DeviceSlotConfig()));
            Assert.True(SettingsService.IsDeviceConfigConfigured(new DeviceSlotConfig { GameColorHoldSeconds = 900 }));
            var data = SettingsService.BuildDeviceSlotConfigData(new DeviceSlotConfig(), 3, Guid.Empty);
            Assert.False(SettingsService.IsDeviceSlotConfigDataConfigured(data));
            data.GameColorHoldSeconds = 900;
            Assert.True(SettingsService.IsDeviceSlotConfigDataConfigured(data));
        }
    }

    /// <summary>The list of the Keep the Game's Color box: each length in
    /// words, in the language of the moment.</summary>
    [Collection("CultureSwitching")]
    public class GameColorHoldChoiceTests
    {
        [Fact]
        public void TheListNamesEveryLength_AndWordsItselfAgainInAnotherLanguage()
        {
            var before = CultureInfo.CurrentUICulture;
            try
            {
                Strings.ChangeCulture(CultureInfo.GetCultureInfo("en"));
                var all = GameColorHoldChoice.All;
                Assert.Equal(GameColorHold.Steps.ToArray(), all.Select(c => c.Seconds));
                Assert.Equal(new[]
                {
                    "1 second", "2 seconds", "5 seconds", "10 seconds", "15 seconds", "30 seconds",
                    "1 minute", "2 minutes", "5 minutes", "10 minutes", "15 minutes", "30 minutes", "60 minutes",
                    "Until the Game Closes",
                }, all.Select(c => c.Label));
                // A screen reader names a list's data item by its ToString.
                Assert.All(all, c => Assert.Equal(c.Label, c.ToString()));

                // The same items reword themselves, so no box loses its
                // selection.
                var reworded = new List<int>();
                void Heard(object sender, System.ComponentModel.PropertyChangedEventArgs e)
                {
                    Assert.Equal(nameof(GameColorHoldChoice.Label), e.PropertyName);
                    reworded.Add(((GameColorHoldChoice)sender).Seconds);
                }
                foreach (var choice in all) choice.PropertyChanged += Heard;
                try { Strings.ChangeCulture(CultureInfo.GetCultureInfo("de")); }
                finally { foreach (var choice in all) choice.PropertyChanged -= Heard; }
                Assert.Same(all, GameColorHoldChoice.All);
                Assert.Equal(GameColorHold.Steps.ToArray().Order(), reworded.Order());
                Assert.Equal("15 Sekunden", all.Single(c => c.Seconds == 15).Label);
                Assert.Equal("1 Minute", all.Single(c => c.Seconds == 60).Label);
                Assert.Equal(Strings.Instance.Pad_Lighting_GameColorHold_GameCloses, all[^1].Label);
            }
            finally
            {
                Strings.ChangeCulture(before);
            }
        }
    }

    /// <summary>One virtual controller's game lights over the holds of its
    /// slot's devices (#629).</summary>
    [Collection("PeripheralOutputStatics")]
    public sealed class GameLightbarHoldTests : IDisposable
    {
        private const long T0 = 1_000_000;

        public GameLightbarHoldTests()
        {
            GameLightbarCapture.ResetForTest();
            GameProgramWatch.FrontSeam = static () => 0;
        }

        public void Dispose()
        {
            GameLightbarCapture.ResetForTest();
            GameProgramWatch.FrontSeam = null;
        }

        private static bool Color(GameLightbar bar, int rgb, long at)
        {
            bar.NoteFrame(at, setsColor: true);
            return bar.Capture((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb, at);
        }

        private static int? Last(GameLightbar bar, long at, int seconds)
        {
            bar.Read(at, seconds, out _, out int? last);
            return last;
        }

        /// <summary>One second is shorter than the 1.5 seconds a write counts
        /// as the game's, and it still ends after one. What the game sends
        /// next brings no color back unless it writes one, and the same color
        /// again is then a change to show.</summary>
        [Fact]
        public void OneSecond_EndsAfterASecond_AndOnlyAnotherColorStartsTheNext()
        {
            var bar = new GameLightbar();
            Assert.True(bar.SetHolds(GameColorHold.SetOf(1), T0));
            Assert.True(Color(bar, 0x112233, T0));
            Assert.Equal(0x112233, Last(bar, T0 + 999, 1));
            Assert.Equal(T0 + 1000, bar.NextChangeAt(T0 + 10));
            Assert.Null(Last(bar, T0 + 1000, 1));
            Assert.Equal(new GameLightState(GameLightbarPhase.None, 0, 0), bar.State(T0 + 1000));

            bar.NoteFrame(T0 + 1200);
            Assert.Null(Last(bar, T0 + 1200, 1));
            Assert.True(Color(bar, 0x112233, T0 + 1300), "the same color again after a hold ended");
            Assert.Equal(0x112233, Last(bar, T0 + 1300, 1));
            Assert.False(Color(bar, 0x112233, T0 + 1400), "nothing ended since");
        }

        /// <summary>Two devices of a slot: each keeps the color for its own
        /// length, and each end is a change the watcher waits for. With a
        /// length past fifteen seconds it also looks for the game each second,
        /// for as long as the color would stand without one.</summary>
        [Fact]
        public void EachDeviceKeepsTheColorForItsOwnLength()
        {
            var bar = new GameLightbar();
            bar.SetHolds(GameColorHold.DefaultSet | GameColorHold.SetOf(900), T0);
            Color(bar, 0x112233, T0);
            Assert.Equal(new GameLightState(GameLightbarPhase.Fresh, 2, 0), bar.State(T0));
            Assert.Equal(T0 + 1000, bar.NextChangeAt(T0));
            Assert.Equal(T0 + GameLightbarCapture.GraceMs, bar.NextChangeAt(T0 + 1000));

            long held = T0 + GameLightbarCapture.GraceMs;
            Assert.Equal(new GameLightState(GameLightbarPhase.Held, 2, 0), bar.State(held));
            Assert.Equal(held + 1000, bar.NextChangeAt(held));
            Assert.Equal(T0 + 15_000, bar.NextChangeAt(T0 + 14_500));

            Assert.Null(Last(bar, T0 + 15_000, 15));
            Assert.Equal(0x112233, Last(bar, T0 + 15_000, 900));
            Assert.Equal(new GameLightState(GameLightbarPhase.Held, 1, 0), bar.State(T0 + 15_000));
            Assert.Equal(T0 + 900_000, bar.NextChangeAt(T0 + 15_000));

            // Rumble after twenty seconds keeps the longer one alone.
            bar.NoteFrame(T0 + 20_000);
            Assert.Null(Last(bar, T0 + 20_000, 15));
            Assert.Equal(T0 + 920_000, bar.NextChangeAt(T0 + 20_000));
            Assert.Null(Last(bar, T0 + 920_000, 900));
            Assert.Equal(long.MaxValue, bar.NextChangeAt(T0 + 920_000));
        }

        /// <summary>The player lights a game set are kept as long, on a count
        /// of their own: a color never written holds nothing.</summary>
        [Fact]
        public void ThePlayerLightsKeepACountOfTheirOwn()
        {
            var bar = new GameLightbar();
            bar.SetHolds(GameColorHold.SetOf(30), T0);
            bar.NoteFrame(T0, setsPlayerLights: true);
            Assert.Equal(new GameLightState(GameLightbarPhase.None, 0, 1), bar.State(T0));
            Assert.Equal(T0 + 1000, bar.NextChangeAt(T0));
            Assert.Equal(T0 + 30_000, bar.NextChangeAt(T0 + 15_000));
            Color(bar, 0x112233, T0 + 10_000);
            Assert.Equal(1, bar.State(T0 + 40_000 - 1).PlayerHolds);
            Assert.Equal(new GameLightState(GameLightbarPhase.None, 0, 0), bar.State(T0 + 40_000));
        }

        /// <summary>Choosing a longer length while the color still shows
        /// keeps it longer. Choosing one after it ended brings nothing
        /// back.</summary>
        [Fact]
        public void ALongerChoice_ExtendsAColorThatShows_AndBringsNoEndedOneBack()
        {
            var bar = new GameLightbar();
            Color(bar, 0x112233, T0);
            bar.SetHolds(GameColorHold.SetOf(900), T0 + 14_999);
            Assert.Equal(0x112233, Last(bar, T0 + 60_000, 900));
            Assert.False(bar.SetHolds(GameColorHold.SetOf(900), T0 + 60_000), "the same lengths are no change");

            var late = new GameLightbar();
            Color(late, 0x112233, T0);
            late.NoteFrame(T0, setsPlayerLights: true);
            late.SetHolds(GameColorHold.SetOf(900), T0 + 15_000);
            Assert.Null(Last(late, T0 + 15_000, 900));
            Assert.Equal(new GameLightState(GameLightbarPhase.None, 0, 0), late.State(T0 + 15_000));
        }

        /// <summary>The watcher owes a look at once when a hold ended that it
        /// has not reported, and waits for the next end otherwise.</summary>
        [Fact]
        public void TheWatcherWaitsForTheNextEnd_OfAnyDevice()
        {
            var bar = new GameLightbar();
            bar.SetHolds(GameColorHold.DefaultSet | GameColorHold.SetOf(900), T0);
            GameLightbarCapture.Publish(3, bar);
            Color(bar, 0x112233, T0);
            bar.Reported = bar.State(T0 + 2000);
            Assert.Equal(1000, GameLightbarCapture.NextWatchMs(T0 + 2000));
            Assert.Equal(500, GameLightbarCapture.NextWatchMs(T0 + 14_500));
            Assert.Equal(1, GameLightbarCapture.NextWatchMs(T0 + 15_000));
            bar.Reported = bar.State(T0 + 15_000);
            Assert.Equal(885_000, GameLightbarCapture.NextWatchMs(T0 + 15_000));
            bar.Reported = bar.State(T0 + 900_000);
            Assert.Equal(System.Threading.Timeout.Infinite, GameLightbarCapture.NextWatchMs(T0 + 900_000));
        }
    }
}
