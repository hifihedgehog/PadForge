using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using PadForge.Engine.RemotePlay;
using PadForge.Engine.RemotePlay.Link;

namespace PadForge.Services.RemotePlay
{
    /// <summary>
    /// What a device that watches and this PC say to each other, in JSON text.
    /// A browser's page says it over its socket (<see cref="RemotePlayWeb"/>),
    /// a linked PC over Remote Link (<see cref="RemotePlayLink"/>).
    ///
    /// <para>The device speaks first:
    /// <c>{type:"ask", name, resume, pad, view}</c>, then
    /// <c>{type:"view", view}</c> for each change and <c>{type:"leave"}</c> to
    /// stop. It hears <c>waiting</c>, <c>allowed</c> and <c>ended</c>, each once
    /// it is so. Once a browser is allowed it makes a WebRTC offer,
    /// <c>{type:"offer", turn, sdp, stream}</c>, and hears
    /// <c>{type:"answer", turn, sdp}</c>. The picture goes past the talk from
    /// then on. <c>{type:"rest", on}</c> says that nobody looks at the picture,
    /// or somebody does again. <c>{type:"held", on}</c> tells the device that
    /// Windows keeps the desktop to itself, or no longer.</para>
    ///
    /// <para><c>displays:[{id, width, height, main, rate}]</c> in <c>allowed</c>
    /// are the displays that the device can pick from, and
    /// <c>{type:"displays", displays}</c> says that they are others now.</para>
    ///
    /// <para><c>view</c> is what the device picked (<see cref="RemotePlayView"/>),
    /// and this PC says all of it in <c>waiting</c> and <c>allowed</c>. With
    /// <c>custom: true</c> the picture is made by <c>lines</c>, <c>frames</c>,
    /// <c>kbit</c> and <c>codec</c>, where 0 and "" leave the choice to this PC. A
    /// device says <c>quality: "best"</c> beside it, for a PC that does not know
    /// it. A <c>quality</c> without the word ends it.</para>
    ///
    /// <para><c>stream:{width, height, rate, codecs, channels}</c> is the device's
    /// room for the picture, the most pictures a second it takes, and in
    /// <c>codecs:[{codec, width, height}]</c> what it decodes, its favorite
    /// first, each with its largest picture. <c>asIs: true</c> beside a size says
    /// that the decoder takes it as it is and not turned by 90 degrees,
    /// <c>rate</c> and <c>bits</c> how many pictures and bits a second it takes at
    /// most, and <c>hdr: true</c> that it takes HDR and its display shows that now.
    /// Without that list it is H.264 alone. <c>channels</c> is 8 for a device that
    /// plays 7.1, 6 for 5.1, and not there for stereo. <c>{type:"view", stream}</c>
    /// says that one of them is another now, also because the device could not keep
    /// up. What was picked in <c>view</c> may go beyond the room, and never beyond
    /// what the device decodes.</para>
    ///
    /// <para><c>input</c> in <c>allowed</c> says whether the device may also
    /// control this PC, and <c>{type:"input", on}</c> that the user changed
    /// that. <c>kept</c> says that this PC's list has the device, which is
    /// where the user can change it. What it does here comes as
    /// <see cref="PlayPageInput"/> reads it. After a second without a word this
    /// PC lets go of what the device holds, and says
    /// <c>{type:"released"}</c>.</para>
    ///
    /// <para><c>{type:"pointer"}</c> asks whether this PC shows its pointer, and
    /// hears <c>{type:"pointer", shown, x, y}</c>. A device that moves the mouse
    /// hears it also when a program has hidden the pointer or shows it again.
    /// <c>x</c> and <c>y</c> are its place in the picture, and missing when it is
    /// on another display.</para>
    ///
    /// <para>A linked PC's <c>ask</c> can also name one of its places in
    /// <c>viewer</c>, and say <c>controllers: false</c> when its controllers do
    /// not play here. In its <c>stream</c> it can also say <c>soundFrames</c>, the
    /// most frames of 10 ms that it takes in one packet of sound, and gets one in
    /// each when it does not. The <c>allowed</c> that it hears has a <c>stream</c>
    /// too, with the numbers of its packets, and in <c>rate</c> the most pictures a
    /// second that this PC gives. That is 120 when it is not there. A place that
    /// stops while it has no talk begins one with <c>{type:"leave", resume}</c>, the
    /// token of the session it means. Nothing is said to that.</para>
    /// </summary>
    internal sealed class RemotePlayTalk(RemotePlaySessions sessions, RemotePlayHost host)
    {
        /// <summary>One message, or null for what is not a JSON
        /// object.</summary>
        internal static JsonElement? Read(ReadOnlyMemory<byte> json)
        {
            try
            {
                using var message = JsonDocument.Parse(json);
                return message.RootElement.ValueKind == JsonValueKind.Object ? message.RootElement.Clone() : null;
            }
            catch (JsonException) { return null; }
        }

        internal static string Text(JsonElement message, string name) => PlayPageInput.Text(message, name);

        private static int Whole(JsonElement message, string name)
            => message.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out int n) ? n : 0;

        /// <summary>The line of a device whose message asks to watch.</summary>
        internal RemotePlayLine Ask(JsonElement message, string address, string key = null, string peer = null, bool plain = false)
            => sessions.Ask(new RemotePlayAsk(Text(message, "name"), address, key, peer, Text(message, "resume"), Text(message, "pad"),
                new RemotePlayView().With(message.TryGetProperty("view", out var view) ? view : default), Text(message, "viewer"), plain,
                !message.TryGetProperty("controllers", out var controllers) || controllers.ValueKind != JsonValueKind.False));

        /// <summary>Does what a device says after that.</summary>
        /// <param name="local">Where the browser that makes this offer reaches
        /// the PC for its picture, or null when nothing leads there.</param>
        internal void Hear(RemotePlayLine line, JsonElement message, Func<JsonElement, IPEndPoint> local)
        {
            switch (Text(message, "type"))
            {
                case "offer":
                    // A page that was open while PadForge was updated may say its size in another way.
                    if (host.Answer(line, local(message), Text(message, "sdp") ?? "", LinkStreamWish.Read(message) ?? new LinkStreamWish(0, 1920, 1080, 60)) is { } sdp)
                        line.Tell(new RemotePlayAnswer(Whole(message, "turn"), sdp));
                    break;
                case "view":
                    if (message.TryGetProperty("view", out var view)) sessions.Look(line, v => v.With(view));
                    if (LinkStreamWish.Read(message) is { } room) sessions.Fit(line, room);
                    break;
                case "rest": sessions.Rest(line, message.TryGetProperty("on", out var on) && on.ValueKind == JsonValueKind.True); break;
                case "leave": sessions.Leave(line); break;
                case "pointer": sessions.InputOf(line)?.AskPointer(); break;
                default: PlayPageInput.Give(message, sessions.InputOf(line)); break;
            }
        }

        /// <summary>One news as the device reads it. It calls this PC by its
        /// name, and offers its displays.</summary>
        /// <param name="line">The device's connection, which knows what displays it
        /// was told. Null when all there is to say is that it ended.</param>
        internal JsonObject Words(RemotePlayNews news, RemotePlayLine line)
        {
            if (news.Answer is { } answer) return new() { ["type"] = "answer", ["turn"] = answer.Turn, ["sdp"] = answer.Sdp };
            if (news.Held is { } held) return new() { ["type"] = "held", ["on"] = held };
            if (news.Released) return new() { ["type"] = "released" };
            if (news.Displays is { } displays) return new() { ["type"] = "displays", ["displays"] = Listed(displays) };
            if (news.Pointer is { } pointer)
            {
                var words = new JsonObject { ["type"] = "pointer", ["shown"] = pointer.Shown };
                if (pointer.At is { } at) (words["x"], words["y"]) = (at.X, at.Y);
                return words;
            }
            int seconds = (int)Math.Ceiling(news.Left.TotalSeconds);
            if (news.End is { } end)
            {
                string why = end.ToString();
                return new() { ["type"] = "ended", ["why"] = char.ToLowerInvariant(why[0]) + why.Substring(1), ["seconds"] = seconds };
            }
            if (news.State == null) return new() { ["type"] = "input", ["on"] = news.Input };
            bool allowed = news.State != RemotePlayState.Waiting;
            return new()
            {
                ["type"] = allowed ? "allowed" : "waiting", ["input"] = allowed && news.Input == true, ["kept"] = news.Kept,
                ["pc"] = Environment.MachineName, ["seconds"] = seconds, ["resume"] = news.Resume, ["pad"] = news.Pad,
                ["view"] = JsonSerializer.SerializeToNode(news.View.ForPage()),
                ["displays"] = allowed ? Listed(line.FirstDisplays(host.Displays)) : null,
            };
        }

        private static JsonNode Listed(IReadOnlyList<RemotePlayDisplay> displays)
            => JsonSerializer.SerializeToNode(displays.Select(d => new { id = d.Id, width = d.Width, height = d.Height, main = d.Main, rate = d.Rate }));
    }
}
