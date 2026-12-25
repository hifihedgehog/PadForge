using System.Net;
using System.Text;
using PadForge.Engine.RemotePlay.Media;

namespace PadForge.Engine.RemotePlay.Rtc;

/// <summary>
/// The answer to a browser that offers to receive: one m-line back for each
/// of its own, all on one port (BUNDLE, RFC 9143 7.3.3), ICE-lite with one
/// host candidate, DTLS server, and only the lines that change something in
/// a browser. The set is the one libdatachannel src/description.cpp and
/// FFmpeg libavformat/whip.c write, read from the answering side.
/// </summary>
public sealed class SdpAnswer
{
    private const string Sequence = "http://www.ietf.org/id/draft-holmer-rmcat-transport-wide-cc-extensions-01",
                         PlayoutDelay = "http://www.webrtc.org/experiments/rtp-hdrext/playout-delay",
                         Mid = "urn:ietf:params:rtp-hdrext:sdes:mid";

    /// <summary>H.264 profiles by the first four digits of profile-level-id, the best one first: constrained high, high,
    /// main, constrained baseline, baseline. Packetization mode 1 only. Every browser takes one of them (RFC 7742 5).</summary>
    private static readonly string[] s_h264Profiles = ["640c", "6400", "4d00", "42e0", "4200"];

    public string Text { get; private set; }
    public MediaPlan Plan { get; } = new();
    /// <summary>The first four digits of the H.264 profile the browser took, for the encoder.</summary>
    public string H264Profile { get; private set; }

    /// <returns>The answer, or null when the browser does not take H.264.</returns>
    internal static SdpAnswer Make(SdpOffer offer, IPEndPoint host, IceLiteAgent ice, string fingerprint)
    {
        var answer = new SdpAnswer();
        var plan = answer.Plan;
        var lines = new List<string>();
        var bundled = new List<string>();
        foreach (var m in offer.Media)
        {
            bool video = m.Kind == "video" && plan.Video < 0, audio = m.Kind == "audio" && plan.Audio < 0;
            int payload = !m.Receives ? -1
                : video ? answer.PickVideo(m)
                : audio ? m.Payloads.Find(p => m.IsCodec(p, "opus")) is > 0 and var opus ? opus : -1
                : -1;
            if (payload < 0)
            {
                lines.AddRange([$"m={m.Kind} 0 UDP/TLS/RTP/SAVPF 0", "c=IN IP4 0.0.0.0", "a=inactive", "a=mid:" + m.Mid]);
                continue;
            }

            bundled.Add(m.Mid);
            // HEVC in front, since the picture goes out in it where the PC has an encoder for it. H.264 stays in the answer
            // for one that has none or whose encoder fails: a change needs no other answer.
            int hevc = video ? m.Payloads.Find(p => IsMain(m, p)) : 0;
            var codecs = new List<(int Type, int Repair)>();
            if (hevc > 0) codecs.Add((hevc, RepairOf(m, hevc)));
            codecs.Add((payload, video ? RepairOf(m, payload) : 0));
            bool repairs = codecs.Exists(c => c.Repair > 0);
            var extensions = new RtpExtensions(Extension(m, Sequence), video ? Extension(m, PlayoutDelay) : (byte)0,
                                               m.Mid.Length is > 0 and <= 16 ? Extension(m, Mid) : (byte)0, m.Mid);
            string family = host.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6 ? "IP6" : "IP4";
            lines.AddRange([
                $"m={m.Kind} {host.Port} UDP/TLS/RTP/SAVPF {string.Join(' ', codecs.SelectMany(c => c.Repair > 0 ? new[] { c.Type, c.Repair } : [c.Type]))}",
                $"c=IN {family} {host.Address}",
                "a=mid:" + m.Mid, "a=sendonly", "a=rtcp-mux", "a=rtcp-rsize",
                "a=ice-ufrag:" + ice.Fragment, "a=ice-pwd:" + ice.Password,
                "a=fingerprint:sha-256 " + fingerprint, "a=setup:passive",
                // The priority of a host candidate, component 1 (RFC 8445 5.1.2).
                $"a=candidate:1 1 udp 2130706431 {host.Address} {host.Port} typ host", "a=end-of-candidates"]);
            if (m.SendsClock) lines.Add("a=rtcp-xr:rcvr-rtt=all");
            uint ssrc = video ? plan.VideoSsrc : plan.AudioSsrc;
            foreach (var (type, repair) in codecs)
            {
                lines.Add($"a=rtpmap:{type} {m.Formats[type]}");
                if (audio) lines.Add($"a=fmtp:{type} minptime=10;useinbandfec=1;stereo=1;sprop-stereo=1");
                else
                {
                    if (m.Parameters.TryGetValue(type, out var parameters)) lines.Add($"a=fmtp:{type} {parameters}");
                    lines.AddRange([$"a=rtcp-fb:{type} nack", $"a=rtcp-fb:{type} nack pli", $"a=rtcp-fb:{type} ccm fir"]);
                    if (repair > 0) lines.AddRange([$"a=rtpmap:{repair} rtx/90000", $"a=fmtp:{repair} apt={type}"]);
                }
                // The browser tells when each packet arrived, and RateControl works out the rate. With goog-remb in its place the
                // browser sends its own estimate, which takes a minute to come back after a short dip.
                if (extensions.Sequence != 0) lines.Add($"a=rtcp-fb:{type} transport-cc");
            }
            if (video)
            {
                (plan.Video, plan.Repair) = Numbers(codecs[^1]);
                if (hevc > 0) (plan.Hevc, plan.HevcRepair) = Numbers(codecs[0]);
                plan.VideoExtensions = extensions;
                if (repairs) lines.Add($"a=ssrc-group:FID {ssrc} {plan.RepairSsrc}");
            }
            else
            {
                plan.Audio = payload;
                plan.AudioExtensions = extensions;
            }
            if (extensions.Sequence != 0) lines.Add($"a=extmap:{extensions.Sequence} {Sequence}");
            if (extensions.PlayoutDelay != 0) lines.Add($"a=extmap:{extensions.PlayoutDelay} {PlayoutDelay}");
            if (extensions.Mid != 0) lines.Add($"a=extmap:{extensions.Mid} {Mid}");
            lines.Add($"a=msid:{MediaPlan.Name} {m.Kind}");
            lines.Add($"a=ssrc:{ssrc} cname:{MediaPlan.Name}");
            if (repairs) lines.Add($"a=ssrc:{plan.RepairSsrc} cname:{MediaPlan.Name}");
        }
        if (plan.Video < 0) return null;

        var text = new StringBuilder();
        foreach (var line in (string[])["v=0", "o=- 1 1 IN IP4 127.0.0.1", "s=-", "t=0 0", "a=ice-lite", "a=group:BUNDLE " + string.Join(' ', bundled), .. lines])
            text.Append(line).Append("\r\n");
        answer.Text = text.ToString();
        return answer;
    }

    /// <summary>A header extension's number, or 0 when it is not offered or does not fit the one-byte form.</summary>
    private static byte Extension(SdpMedia m, string name) => m.Extensions.TryGetValue(name, out int id) && id is >= 1 and <= 14 ? (byte)id : (byte)0;

    /// <summary>The repairs of a codec, or 0 when the browser takes none.</summary>
    private static int RepairOf(SdpMedia m, int payload) => m.Payloads.Find(p => m.IsCodec(p, "rtx") && m.Parameter(p, "apt") == payload.ToString());

    private static (int Type, int Repair) Numbers((int Type, int Repair) codec) => (codec.Type, codec.Repair > 0 ? codec.Repair : -1);

    /// <summary>Whether that is HEVC's Main profile, which every decoder for it has, with all of a picture in one stream.
    /// What is not named is just that (RFC 7798 7.1). The level that comes with it does not count: Safari names none, which
    /// would mean 1280x720, and decodes far more. How large a picture may be comes with the page's list.</summary>
    private static bool IsMain(SdpMedia m, int payload)
        => m.IsCodec(payload, "H265") && (m.Parameter(payload, "profile-id") ?? "1") == "1"
            && string.Equals(m.Parameter(payload, "tx-mode") ?? "SRST", "SRST", StringComparison.OrdinalIgnoreCase);

    private int PickVideo(SdpMedia m)
    {
        foreach (var profile in s_h264Profiles)
        {
            int payload = m.Payloads.Find(p => m.IsCodec(p, "H264") && m.Parameter(p, "packetization-mode") == "1"
                && m.Parameter(p, "profile-level-id")?.StartsWith(profile, StringComparison.OrdinalIgnoreCase) == true);
            if (payload > 0) { H264Profile = profile; return payload; }
        }
        return -1;
    }
}
