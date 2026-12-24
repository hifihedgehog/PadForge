using System.Net;
using System.Text;
using System.Text.Json;
using PadForge.Engine;
using PadForge.Engine.RemotePlay;
using PadForge.Engine.RemotePlay.Link;
using PadForge.Engine.RemotePlay.Rtc;

namespace PadForge.Services.RemotePlay
{
    /// <summary>
    /// Remote Play for the PCs that are linked with this one. A linked PC that
    /// shows the picture itself gets it over the link's direct way. One that
    /// passes a browser's page on gets the talk alone, and that browser
    /// connects to this PC as one on its own page does.
    ///
    /// <para>What somebody there does with touch, mouse and keyboard comes with
    /// the stream, or beside the text of a page's talk. The device's
    /// <see cref="RemotePlayInput"/> takes both, while the user lets
    /// it.</para>
    /// </summary>
    internal sealed class RemotePlayLink
    {
        /// <summary>What a linked PC decodes: H.264's High profile, as every
        /// graphics card of the last ten years does.</summary>
        private const string Profile = "6400";

        /// <summary>For a watching PC that does not say how many pictures a
        /// second its display shows.</summary>
        private const int UsualRate = 60;

        private readonly RemotePlaySessions _sessions;
        private readonly RemotePlayHost _host;
        private readonly RemotePlayTalk _words;
        private readonly Func<string, string> _nameOf;
        private readonly Func<string, IPAddress> _addressOf;
        private readonly Func<int> _port;
        private readonly Func<string, bool> _trusted;

        /// <param name="nameOf">The name a linked PC has here, from its
        /// fingerprint.</param>
        /// <param name="addressOf">The address the link reaches that PC at, or
        /// null while only a relay does.</param>
        /// <param name="port">The UDP port of a browser's picture.</param>
        /// <param name="trusted">Whether the user has not removed the PC with that
        /// fingerprint. Null when each one counts.</param>
        internal RemotePlayLink(RemotePlaySessions sessions, RemotePlayHost host, Func<string, string> nameOf, Func<string, IPAddress> addressOf, Func<int> port,
            Func<string, bool> trusted = null)
        {
            (_sessions, _host, _nameOf, _addressOf, _port, _trusted) = (sessions, host, nameOf, addressOf, port, trusted ?? (_ => true));
            _words = new RemotePlayTalk(sessions, host);
        }

        /// <summary>A linked PC begins to talk about watching this one.</summary>
        internal void Open(LinkTalk talk)
        {
            var viewer = new Viewer(this, talk);
            talk.MessageArrived = viewer.Hear;
            talk.Closed = _ => viewer.Close();
        }

        /// <summary>One request, from "ask" to its end. The talk calls its
        /// handlers one after the other, and <see cref="TellAsync"/> runs
        /// beside them.</summary>
        private sealed class Viewer(RemotePlayLink link, LinkTalk talk)
        {
            private RemotePlayLine _line;
            /// <summary>What the watching PC wants of a stream, its size as of
            /// now, or null for a browser's page.</summary>
            private LinkStreamWish? _wish;
            private RemotePlayStream _stream;

            internal void Hear(string json)
            {
                if (RemotePlayTalk.Read(Encoding.UTF8.GetBytes(json)) is not { } message) return;
                if (_line == null) { Ask(message); return; }
                if (_wish is { } wish)
                {
                    if (RemotePlayTalk.Text(message, "type") == "offer") return;
                    if (LinkStreamWish.Read(message) is { } room) _wish = room with { Slot = wish.Slot, Rate = room.Rate > 0 ? room.Rate : wish.Rate };
                }
                link._words.Hear(_line, message, Local);
            }

            private void Ask(JsonElement message)
            {
                string type = RemotePlayTalk.Text(message, "type");
                // A window that closed while it had no request. It asks for nothing, so no card comes of it.
                if (type == "leave") link._sessions.Leave(talk.PeerFingerprint, RemotePlayTalk.Text(message, "resume"));
                // What a PC said before the user removed it can still arrive.
                if (type != "ask" || !link._trusted(talk.PeerFingerprint)) { talk.End(); return; }
                _wish = LinkStreamWish.Read(message);
                if (_wish != null && !talk.IsDirect)
                {
                    // The other PC looks for a direct way and asks again. Nobody is asked before there is one.
                    End(RemotePlayEnd.Unreachable);
                    return;
                }
                _line = link._words.Ask(message, link._nameOf(talk.PeerFingerprint), peer: talk.PeerFingerprint);
                // The user may have removed it just now, and stopped its places before this one was there.
                if (!link._trusted(talk.PeerFingerprint)) link._sessions.StopPeer(talk.PeerFingerprint);
                _ = TellAsync(_line, _wish?.Slot);
            }

            /// <summary>Tells the other PC each news of its line. The last one
            /// ends the talk, and so does a line that ends without one, because
            /// this PC slept. The other PC begins a new talk then.</summary>
            /// <param name="slot">The number it wants for the stream, or
            /// null.</param>
            private async Task TellAsync(RemotePlayLine line, int? slot)
            {
                var page = new PageInput(link._sessions, line);
                try
                {
                    await foreach (var news in line.News.ReadAllAsync().ConfigureAwait(false))
                    {
                        // While nobody takes what a page does, the other PC forgets what of it still waits there, as the rest of a long text.
                        if (slot == null && news.Input is { } on) talk.Input = on && news.State != RemotePlayState.Waiting ? page : null;
                        var words = link._words.Words(news);
                        if (news.End != null) talk.End(words.ToJsonString());
                        else if (slot is not { } number || news.State != RemotePlayState.Allowed) talk.Say(words.ToJsonString());
                        else if (talk.OpenStream(number) is { } way)
                        {
                            words["stream"] = way.Terms;
                            // Until the other PC has heard this, it cannot open a packet.
                            talk.Say(words.ToJsonString(), () => Start(way));
                        }
                        // The talk is over, or 256 streams run. A PC that is allowed and gets no stream gives up by itself.
                        else talk.Say(words.ToJsonString());
                    }
                    talk.End();
                }
                catch (Exception e)
                {
                    SdlDiagLog.WriteLine("REMOTE PLAY link: " + e);
                    link._sessions.Fail(line);
                    End(RemotePlayEnd.Failed);
                }
            }

            private void End(RemotePlayEnd why) => talk.End(link._words.Words(new RemotePlayNews(null, why, default)).ToJsonString());

            private void Start(LinkStream way)
            {
                var wish = _wish.Value;
                int fps = wish.Rate > 0 ? (int)Math.Round(wish.Rate) : UsualRate;
                _stream = link._host.Make(_line, way, way.Dispose, way.Plan, Profile, wish.Width, wish.Height, fps, linked: true);
                way.RtcpArrived = _stream.Hear;
                way.Input = _stream.Input;
                if (!link._sessions.Show(_line, _stream)) { _stream.End(); return; }
                // Its reports show the other PC that this one is there, before the first picture is.
                _stream.Start();
            }

            /// <summary>Where a browser behind the other PC reaches this one:
            /// the address that Windows answers it from. One that runs on that PC
            /// itself names no address of its own, and comes the way the link
            /// does.</summary>
            private IPEndPoint Local(JsonElement offer)
            {
                IPAddress local = null;
                if (IPAddress.TryParse(RemotePlayTalk.Text(offer, "from"), out var browser) && !IPAddress.IsLoopback(browser))
                    local = HostAddress.Toward(browser);
                if (local == null && link._addressOf(talk.PeerFingerprint) is { } pc) local = HostAddress.Toward(pc);
                return local == null ? null : new IPEndPoint(local, link._port());
            }

            /// <summary>The talk is over, and its stream with it. A device that
            /// did not mean it comes back with another one.</summary>
            internal void Close()
            {
                _stream?.End();
                link._sessions.Lost(_line);
            }
        }

        /// <summary>What a page behind another PC does here. Each of its offers
        /// makes another stream, so the one it has is looked up at each
        /// call.</summary>
        private sealed class PageInput(RemotePlaySessions sessions, RemotePlayLine line) : IPlayInputOutput
        {
            private RemotePlayInput Now => sessions.InputOf(line);

            public void Move(int x, int y) => Now?.Move(x, y);
            public void Point(int x, int y) => Now?.Point(x, y);
            public void Apply(in PlayInputEvent input) => Now?.Apply(input);
            public void Touch(ReadOnlySpan<PlayTouch> touches) => Now?.Touch(touches);
        }
    }
}
