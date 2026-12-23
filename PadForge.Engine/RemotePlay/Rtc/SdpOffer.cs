using System.Globalization;

namespace PadForge.Engine.RemotePlay.Rtc;

/// <summary>One m-line of a browser's offer.</summary>
internal sealed class SdpMedia
{
    public string Kind = "", Mid = "";
    public bool Receives = true;
    /// <summary>The browser can measure its round trip when the PC gives its clock back (RFC 3611 5.1).</summary>
    public bool SendsClock;
    public readonly List<int> Payloads = [];
    /// <summary>Codec name and clock by payload type, and its parameters.</summary>
    public readonly Dictionary<int, string> Formats = [], Parameters = [];
    /// <summary>Header extension numbers by name.</summary>
    public readonly Dictionary<string, int> Extensions = [];

    /// <summary>One value out of "a=1;b=2", or null.</summary>
    public string Parameter(int payload, string name)
    {
        if (!Parameters.TryGetValue(payload, out var all)) return null;
        foreach (var one in all.Split(';'))
        {
            int equals = one.IndexOf('=');
            if (equals > 0 && one[..equals].Trim().Equals(name, StringComparison.OrdinalIgnoreCase)) return one[(equals + 1)..].Trim();
        }
        return null;
    }

    public bool IsCodec(int payload, string name) => Formats.TryGetValue(payload, out var f) && f.Split('/')[0].Equals(name, StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// A browser's offer, as much of it as the answer needs (RFC 8866, RFC 9429
/// 5.8). It comes from the network, so a malformed one gives null and never
/// an exception.
/// </summary>
internal sealed class SdpOffer
{
    public string Fragment, Fingerprint;
    public readonly List<SdpMedia> Media = [];

    public static SdpOffer Parse(string text)
    {
        if (text == null) return null;
        var offer = new SdpOffer();
        SdpMedia m = null;
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            if (line.StartsWith("m=", StringComparison.Ordinal))
            {
                var words = line[2..].Split(' ');
                offer.Media.Add(m = new SdpMedia { Kind = words[0] });
                foreach (var word in words.Skip(3)) if (Number(word, out int payload)) m.Payloads.Add(payload);
                continue;
            }
            if (!line.StartsWith("a=", StringComparison.Ordinal)) continue;
            int colon = line.IndexOf(':');
            string name = colon < 0 ? line[2..] : line[2..colon], value = colon < 0 ? "" : line[(colon + 1)..];
            if (name == "ice-ufrag") offer.Fragment ??= value;
            else if (name == "fingerprint" && value.StartsWith("sha-256 ", StringComparison.OrdinalIgnoreCase)) offer.Fingerprint ??= value[8..].Trim();
            if (m == null) continue;
            int space = value.IndexOf(' ');
            switch (name)
            {
                case "mid": m.Mid = value; break;
                case "sendonly" or "inactive": m.Receives = false; break;
                case "rtcp-xr": m.SendsClock = value.Contains("rcvr-rtt", StringComparison.Ordinal); break;
                case "rtpmap" when space > 0 && Number(value[..space], out int p): m.Formats[p] = value[(space + 1)..]; break;
                case "fmtp" when space > 0 && Number(value[..space], out int p): m.Parameters[p] = value[(space + 1)..]; break;
                case "extmap" when space > 0 && Number(value[..space].Split('/')[0], out int id): m.Extensions[value[(space + 1)..].Split(' ')[0]] = id; break;
            }
        }
        return offer.Fragment == null || offer.Fingerprint == null || offer.Media.Count == 0 ? null : offer;
    }

    private static bool Number(string s, out int value) => int.TryParse(s, NumberStyles.None, CultureInfo.InvariantCulture, out value);
}
