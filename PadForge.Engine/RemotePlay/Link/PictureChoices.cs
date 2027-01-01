namespace PadForge.Engine.RemotePlay.Link;

/// <summary>
/// What a viewer offers for a picture that is set up by hand, each list from
/// the least up and behind its "Automatic". The page has the same lists in
/// js/play_client.js. A value that was picked before stays in its list, also
/// when another viewer offered it or the PC shows another display now.
/// </summary>
public static class PictureChoices
{
    private static readonly int[] s_lines = [240, 360, 480, 540, 720, 800, 900, 1080, 1200, 1440, 1600, 2160, 2880, 4320];
    private static readonly int[] s_frames = [10, 15, 24, 30, 45, 60, 75, 90, 120, 144, 165, 180, 240, 300, 360, 480];
    private static readonly int[] s_kbit =
    [
        200, 300, 500, 750, 1000, 1500, 2000, 3000, 5000, 8000, 10000, 15000, 20000, 30000, 40000, 50000, 60000, 80000, 100000, 120000, 150000,
        200000, 250000, 300000, 400000, 500000, 600000, 800000
    ];

    /// <summary>A screen that shows fewer still gets this far. Each new picture is on it sooner, and a phone may say less than its screen does
    /// (Safari draws 60 a second on one of 120).</summary>
    private const int EveryViewer = 120;

    /// <summary>Lines, up to the PC's display with its own. A picture is never larger than that.</summary>
    /// <param name="display">The shorter side of the PC's display, or 0 when it has not said it.</param>
    /// <param name="picked">What is picked now, or 0.</param>
    public static int[] Lines(int display, int picked) => Of(s_lines, display, picked);

    /// <summary>Pictures a second, up to what the PC's display shows, and no further than the viewer has use for.</summary>
    /// <param name="display">What the PC's display shows, or 0 when it has not said it.</param>
    /// <param name="viewer">What this screen shows, or 0 when nobody knows.</param>
    /// <param name="picked">What is picked now, or 0.</param>
    public static int[] Frames(int display, int viewer, int picked)
    {
        int most = Math.Max(viewer, EveryViewer);
        return Of(s_frames, display > 0 ? Math.Min(display, most) : most, picked);
    }

    /// <summary>Thousands of bits a second.</summary>
    /// <param name="picked">What is picked now, or 0.</param>
    public static int[] Kbit(int picked) => Of(s_kbit, 0, picked);

    /// <param name="most">Ends the list and stands in it, or 0.</param>
    private static int[] Of(int[] all, int most, int picked)
    {
        var some = new SortedSet<int>(most > 0 ? all.Where(n => n < most).Append(most) : all);
        if (picked > 0) some.Add(picked);
        return [.. some];
    }
}
