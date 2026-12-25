namespace PadForge.Engine.RemotePlay.Media;

/// <summary>Finds the NAL units in an encoder's byte stream (Annex B of ITU-T H.264 and of H.265, which are the same).</summary>
public static class AnnexB
{
    /// <summary>Where each NAL unit starts and how long it is, start codes and trailing zero bytes left out.</summary>
    public static List<(int Start, int Length)> Units(ReadOnlySpan<byte> stream)
    {
        var units = new List<(int, int)>();
        int start = -1;
        for (int at = 0; ;)
        {
            int next = stream[at..].IndexOf([(byte)0, (byte)0, (byte)1]);
            int end = next < 0 ? stream.Length : at + next;
            if (start >= 0)
            {
                while (end > start && stream[end - 1] == 0) end--;
                if (end > start) units.Add((start, end - start));
            }
            if (next < 0) return units;
            at = start = at + next + 3;
        }
    }
}
