using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using PadForge.Engine.RemotePlay.Link;
using PadForge.Engine.RemotePlay.Media;
using PadForge.Services.RemotePlay.Sound;

namespace PadForge.Tests
{
    public partial class LinkServerTests
    {
        /// <summary>Another PC's sound in a window here, over the link's own
        /// sockets: each channel of that PC's output comes from its own speaker.
        /// The window says how many speakers there are. Either output may become
        /// another one meanwhile. What the speakers have no room for, and what
        /// the other PC has more of, arrives as a mix.</summary>
        [Fact]
        public async Task ALinkedPcsWindow_HearsEachChannelFromItsSpeaker()
        {
            int output = 6;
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
                int came = 0;
                watch.SoundReady = packet =>
                {
                    came = packet.Channels;
                    window.Hear(packet);
                };
                Task<bool> Until(Func<bool> done) => WaitUntil(() => { watch.Tick(MediaClock.Now); return done(); }, 30_000);
                async Task Hears(int from, int sent, int speakers)
                {
                    string heard = "";
                    Assert.True(await Until(() => came == sent && RemotePlaySurroundTests.Plays(window, from, speakers, out heard)),
                        $"{from} channels, sent as {came}, on {speakers} speakers are{heard}");
                }
                void Becomes(int channels)
                {
                    output = channels;
                    lock (ears) ears[^1].IsChanged = true;
                }

                Assert.True(await Until(() => window.Asks.SequenceEqual([6])), "nobody asks for 5.1");
                Assert.True(await Until(() => watch.State == LinkWatchState.Waiting), watch.State.ToString());
                pc.Allow();
                await Hears(6, 6, 6);
                Becomes(2);
                await Hears(2, 2, 6);
                Becomes(8);
                await Hears(8, 6, 6);
                window.Channels = 2;
                window.Speaker.Leave();
                await Hears(8, 2, 2);
                Assert.Equal([6, 2], window.Asks);
            }
            foreach (var entry in pc.Sessions.Entries) pc.Sessions.Stop(entry.Id);
            Assert.True(await WaitUntil(() => { lock (ears) return ears.TrueForAll(e => e.Closed); }, 5000));
        }
    }
}
