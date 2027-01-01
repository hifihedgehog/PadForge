using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using PadForge.Engine.RemotePlay.Link;
using PadForge.Engine.RemotePlay.Media;
using PadForge.Engine.Sound;
using PadForge.Services.RemotePlay.Sound;
using PadForge.Services.RemotePlay.Watch;

namespace PadForge.Tests
{
    public partial class LinkServerTests
    {
        /// <summary>The whole way of another PC's sound, from that PC's output
        /// over the link's own sockets to the speakers here, in all nine pairs of
        /// stereo, 5.1 and 7.1. Both outputs change while it plays. Each speaker
        /// has each channel as loud as it belongs there, and each output here has
        /// the settings that its user keeps for it: one is turned down, one is
        /// turned down further and has crossfeed set, which six speakers do not
        /// get, and one was never changed.</summary>
        [Fact]
        public async Task ALinkedPcsSound_IsRightOnEveryOutput_WithTheSettingsOfEach()
        {
            var kept = new WatchOutputs();
            kept.Keep("output 2", "Headset", new SoundShape { EqEnabled = true, EqPreampDb = -3 });
            kept.Keep("output 6", "Receiver", new SoundShape { EqEnabled = true, EqPreampDb = -9, CrossfeedLevel = 9 });
            var turnedDown = new Dictionary<int, double> { [2] = -3, [6] = -9, [8] = 0 };

            int output = 2;
            var ears = new List<RemotePlaySurroundTests.Tones>();
            var sound = new PcSound(() =>
            {
                var ear = new RemotePlaySurroundTests.Tones(output);
                lock (ears) ears.Add(ear);
                return ear;
            });
            using var watches = PlayServer();
            using var pc = new Shown(sound: sound);
            await LinkAsync(watches, pc.Server);
            using var watch = new LinkWatch(() => watches, watches.ConnectedFingerprints()[0], 1600, 900, 60) { Ask = () => new JsonObject { ["viewer"] = "tv1" } };
            using (var window = new RemotePlaySurroundTests.Window(6, () => ("output 6", "", 6), ask: channels => watch.Channels = channels))
            {
                window.Sound.ShapeOf = kept.ShapeOf;
                int came = 0;
                watch.SoundReady = packet =>
                {
                    came = packet.Channels;
                    window.Hear(packet);
                };
                Task<bool> Until(Func<bool> done) => WaitUntil(() => { watch.Tick(MediaClock.Now); return done(); }, 30_000);
                Assert.True(await Until(() => watch.State == LinkWatchState.Waiting), watch.State.ToString());
                pc.Allow();

                foreach (int speakers in new[] { 6, 8, 2 })
                {
                    if (window.Channels != speakers)
                    {
                        window.Channels = speakers;
                        window.Speaker.Leave();
                        Assert.True(await Until(() => window.Sound.Output.Channels == speakers), $"the output with {speakers} channels is not open");
                        window.Forget();
                    }
                    foreach (int channels in new[] { 2, 6, 8 })
                    {
                        output = channels;
                        lock (ears) if (ears.Count > 0) ears[^1].IsChanged = true;
                        var mix = RemotePlaySurroundTests.Mixed(channels, speakers);
                        float gain = (float)Math.Pow(10, turnedDown[speakers] / 20);
                        for (int i = 0; i < mix.GetLength(0); i++) for (int k = 0; k < mix.GetLength(1); k++) mix[i, k] *= gain;
                        string heard = "";
                        bool Right() => came == Math.Min(channels, speakers) && window.Last(10, speakers) is { Length: > 0 } last
                            && RemotePlaySurroundTests.Fits(last, speakers, channels, mix, out heard);
                        Assert.True(await Until(Right), $"{channels} channels, sent as {came}, on {speakers} speakers are{heard}");
                    }
                }
                Assert.Equal([6, 8, 2], window.Asks);
            }
            foreach (var entry in pc.Sessions.Entries) pc.Sessions.Stop(entry.Id);
            Assert.True(await WaitUntil(() => { lock (ears) return ears.TrueForAll(e => e.Closed); }, 5000));
        }
    }
}
