using System.IO;
using System.Reflection;
using PadForge.Services;
using PadForge.Services.Automation.Web;
using PadForge.Services.RemotePlay;
using PadForge.Services.RemotePlay.Sound;
using PadForge.ViewModels;
using static PadForge.Tests.AnswerFromAnotherDeviceTests;

namespace PadForge.Tests
{
    /// <summary>
    /// Mute This PC While Streaming in the app: who counts as watching, what
    /// PadForge.xml has before this PC is mute, and everything that turns its
    /// sound on again. The PC's output is made up. The settings and their file
    /// are real.
    /// </summary>
    public partial class RemotePlayWiringTests
    {
        /// <summary>A phone that asks leaves the sound on. The first one that is
        /// allowed mutes this PC, and the file on the disk names the output
        /// before that. The second one changes nothing, and neither does a
        /// connection that dropped and has its two minutes. After the last one
        /// the sound is on, and the next save forgets the output.</summary>
        [Fact]
        public void WhileSomebodyWatches_ThisPcIsMute() => Mutes((rig, settings, speakers) =>
        {
            var first = rig.Sessions.Ask(new RemotePlayAsk("Pixel 9", "192.168.1.30", WebSecrets.New()));
            Settles(rig);
            Assert.False(speakers.Mute);
            Assert.True(rig.Sessions.Answer(rig.Sessions.Entries.Single().Id, allow: true, remember: false));
            rig.Until(() => speakers.Mute);
            Assert.Equal(new[] { "speakers" }, Assert.Single(speakers.Named));

            rig.Watch();
            rig.Sessions.Lost(first);
            rig.Sessions.Stop(rig.Sessions.Entries.Last().Id);
            Settles(rig);
            Assert.Equal((1, true), (rig.Sessions.Entries.Count, speakers.Mute));
            Assert.Single(speakers.Named);

            rig.Sessions.Stop(rig.Sessions.Entries.Single().Id);
            rig.Until(() => !speakers.Mute);
            Settles(rig);
            Assert.True(settings.IsDirty);
            Assert.DoesNotContain("RemotePlayMutedOutput", File.ReadAllText(Saved(settings)));
        });

        /// <summary>However the watching ends, this PC has its sound
        /// again.</summary>
        [Theory]
        [InlineData("Remote Play's switch")]
        [InlineData("a pause")]
        [InlineData("Stop All")]
        [InlineData("the engine's stop")]
        [InlineData("the setting's switch")]
        [InlineData("Reset to Defaults")]
        [InlineData("PadForge's end")]
        public void TheSoundIsBack_After(string end) => Mutes((rig, settings, speakers) =>
        {
            rig.Watch();
            rig.Until(() => speakers.Mute);
            // The next news comes while the last one still waits for the interface.
            rig.Sessions.Ask(new RemotePlayAsk("Pixel 9", "192.168.1.31", WebSecrets.New()));
            switch (end)
            {
                case "Remote Play's switch": rig.Turn(play: false); break;
                case "a pause": rig.Sessions.Pause(TimeSpan.FromHours(1)); break;
                case "Stop All": rig.Sessions.StopAll(); break;
                case "the engine's stop": rig.Service.Stop(); break;
                case "the setting's switch": rig.Change(d => d.RemotePlayMute = false, nameof(DashboardViewModel.RemotePlayMute)); break;
                case "Reset to Defaults":
                    rig.Vm.Dashboard.PropertyChanged += (from, e) =>
                    {
                        if (e.PropertyName is nameof(DashboardViewModel.RemotePlayMute) or nameof(DashboardViewModel.EnableRemotePlay))
                            Call(rig.Service, "OnDashboardPropertyChanged", from, e);
                    };
                    settings.ResetToDefaults();
                    Assert.False(rig.Vm.Dashboard.RemotePlayMute);
                    break;
                case "PadForge's end": rig.Service.Mute.End(); break;
            }
            // Nothing of it waits for the interface, which may be busy with that end.
            Assert.True(SpinWait.SpinUntil(() => !speakers.Mute, 10_000));
            Settles(rig);
            Assert.False(speakers.Mute);
            Assert.Empty(settings.MutedOutputs.Ids);
        });

        /// <summary>Turned on while somebody watches, the setting counts at
        /// once.</summary>
        [Fact]
        public void TheMutesSwitch_CountsAtOnce() => Mutes((rig, settings, speakers) =>
        {
            rig.Change(d => d.RemotePlayMute = false, nameof(DashboardViewModel.RemotePlayMute));
            rig.Watch();
            Settles(rig);
            Assert.False(speakers.Mute);
            rig.Change(d => d.RemotePlayMute = true, nameof(DashboardViewModel.RemotePlayMute));
            rig.Until(() => speakers.Mute);
        });

        /// <summary>The sound of an output that Windows mutes has to come from
        /// all programs. Where Windows refuses that, as this test host does, the
        /// PC stays on.</summary>
        [Fact]
        public void WithoutThatSound_ThisPcStaysOn() => Mutes((rig, settings, speakers) =>
        {
            speakers.MutesItselfNow = false;
            rig.Watch();
            Settles(rig);
            Assert.False(speakers.Mute);
            Assert.Empty(settings.MutedOutputs.Ids);
        });

        /// <summary>A crash left this PC mute. The next start turns its sound
        /// on, with Remote Play off and without the engine too, and the file
        /// forgets the output.</summary>
        [Fact]
        public void AfterACrash_TheStartTurnsTheSoundOn()
        {
            var (_, settings) = Arrange();
            settings.MutedOutputs.Add("speakers");
            string path = Saved(settings);
            Assert.Contains("<RemotePlayMutedOutput>speakers</RemotePlayMutedOutput>", File.ReadAllText(path));

            Run(rig =>
            {
                rig.Turn(engine: false);
                var next = new SettingsService(rig.Vm);
                rig.Service.SettingsService = next;
                var speakers = new Speakers(path) { Mute = true };
                rig.Service.PlayOutputs = _ => speakers;
                next.LoadFromFile(path);
                Settles(rig);
                Assert.False(speakers.Mute);
                Assert.DoesNotContain("RemotePlayMutedOutput", File.ReadAllText(Saved(next)));
            });
        }

        /// <summary>The setting comes back from the file, and is off in one that
        /// does not name it. The outputs of the file join those of this run, so
        /// a reload forgets none that is still mute. Reset to Defaults leaves
        /// both on record, for an output that is not there now.</summary>
        [Fact]
        public void TheMute_AndItsOutputs_ComeBackFromTheFile()
        {
            var (vm, settings) = Arrange();
            string bare = Saved(settings);
            Assert.DoesNotContain("RemotePlayMutedOutput", File.ReadAllText(bare));
            const string Off = "<RemotePlayMute>false</RemotePlayMute>";
            Assert.Contains(Off, File.ReadAllText(bare));
            File.WriteAllText(bare, File.ReadAllText(bare).Replace(Off, ""));

            vm.Dashboard.RemotePlayMute = true;
            settings.MutedOutputs.Add("headphones");
            string path = Saved(settings);

            var (vm2, settings2) = Arrange();
            settings2.MutedOutputs.Add("speakers");
            settings2.LoadFromFile(path);
            Assert.True(vm2.Dashboard.RemotePlayMute);
            Assert.Equal(new[] { "speakers", "headphones" }, settings2.MutedOutputs.Ids);
            settings2.LoadFromFile(bare);
            Assert.False(vm2.Dashboard.RemotePlayMute);

            vm2.Dashboard.RemotePlayMute = true;
            settings2.ResetToDefaults();
            var saved = Read(Saved(settings2)).AppSettings;
            Assert.False(saved.RemotePlayMute);
            Assert.Equal(new[] { "speakers", "headphones" }, saved.RemotePlayMutedOutputs);
        }

        /// <summary>The program does it at each of its ends and at its start.
        /// The close turns the sound on before the save that forgets the output,
        /// the end of a Windows session before it returns, and a crash beside
        /// the other things it puts right. The start does it whether or not the
        /// engine is to run.</summary>
        [Fact]
        public void EachEndAndEachStart_TurnsTheSoundOn()
        {
            string window = OffLimitsSource.Read("PadForge.App/MainWindow.xaml.cs");
            string closing = FenceSource.Body(window, "private async void OnClosing(object sender, System.ComponentModel.CancelEventArgs e)");
            int tray = closing.IndexOf("HideToTray();", StringComparison.Ordinal), end = closing.IndexOf("_inputService?.Mute.End();", StringComparison.Ordinal);
            Assert.True(tray > 0 && end > tray && closing.IndexOf("_settingsService.Save();", StringComparison.Ordinal) > end);
            int load = window.IndexOf("_settingsService.Initialize();", StringComparison.Ordinal), start = window.IndexOf("_inputService.Mute.Follow();", StringComparison.Ordinal);
            Assert.True(load > 0 && start > load && window.IndexOf("if (startEngine)", StringComparison.Ordinal) > start);
            Assert.StartsWith("_inputService?.Mute.End();", FenceSource.FirstStatement(window, "internal void EndMuteForSessionEnd()"));

            string ending = FenceSource.Body(OffLimitsSource.Read("PadForge.App/App.xaml.cs"), "protected override void OnSessionEnding(SessionEndingCancelEventArgs e)");
            Assert.Contains("EndMuteForSessionEnd();", ending);
            Assert.Contains("try { _mute?.End(); } catch { }",
                FenceSource.Body(OffLimitsSource.Read("PadForge.App/Services/InputService.cs"), "public void PanicQuiesceOutputs()"));
        }

        // ── Helpers ──

        /// <summary>Remote Play runs with the setting on, and saves to a file of
        /// its own.</summary>
        private void Mutes(Action<Rig, SettingsService, Speakers> body)
        {
            Clear();
            Run(rig =>
            {
                string file = NewFile();
                var settings = new SettingsService(rig.Vm);
                var path = typeof(SettingsService).GetField("_settingsFilePath", BindingFlags.Instance | BindingFlags.NonPublic);
                path.SetValue(settings, file);
                rig.Service.SettingsService = settings;
                var speakers = new Speakers(file);
                rig.Service.PlayOutputs = _ => speakers;
                rig.Vm.Dashboard.RemotePlayMute = true;
                rig.Turn(play: true);
                try { body(rig, settings, speakers); }
                // An autosave that is still to come writes nothing.
                finally { path.SetValue(settings, null); }
            });
        }

        /// <summary>All news until now had its turn.</summary>
        private static void Settles(Rig rig)
        {
            var turn = rig.Service.Mute.Follow();
            rig.Until(() => turn.IsCompleted);
        }

        /// <summary>This PC's one output, made up.</summary>
        private sealed class Speakers(string file) : IPcOutputs
        {
            internal volatile bool Mute;
            internal bool MutesItselfNow = true;
            /// <summary>What the file on the disk had at each mute.</summary>
            internal readonly List<string[]> Named = new();

            public string Default => "speakers";
            public bool? IsMute(string id) => Mute;
            public bool MutesItself(string id) => MutesItselfNow;
            public void SetMute(string id, bool on)
            {
                if (on) Named.Add(Read(file).AppSettings.RemotePlayMutedOutputs);
                Mute = on;
            }
            public void Dispose() { }
        }
    }
}
