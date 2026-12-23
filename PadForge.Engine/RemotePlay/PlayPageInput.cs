using System.Text.Json;
using PadForge.Engine.RemotePlay.Link;

namespace PadForge.Engine.RemotePlay;

/// <summary>Takes what somebody does at a page that shows this PC's
/// screen.</summary>
public interface IPlayPageInput : IPlayInputOutput
{
    /// <summary>The page is still there, so what is down stays down. A page's
    /// network can go without a word, so whoever takes its input lets go of
    /// everything a second after the last call of this one.</summary>
    void Hold();

    /// <summary>Everything goes up.</summary>
    void LetGo();
}

/// <summary>
/// Reads what a page sends of it, in JSON text among its other messages. Places
/// run from 0 to 65,535 across the picture.
///
/// <para><c>{type:"touch", at:[[finger, phase, x, y], …]}</c>, one message for
/// each moment, with the finger's number from 0 to 9 and a
/// <see cref="PlayTouchPhase"/>.</para>
///
/// <para><c>{type:"mouse", x, y}</c> puts the pointer at a place, and
/// <c>{type:"mouse", dx, dy}</c> moves it by counts of a mouse.
/// <c>{type:"button", button, on}</c> has the browser's numbers: 0 left, 1
/// middle, 2 right, 3 back, 4 forward. <c>{type:"wheel", x, y}</c> has 120 to a
/// notch, above 0 to the right and away from the user.</para>
///
/// <para><c>{type:"key", code, on}</c> names a key by its place
/// (KeyboardEvent.code), and <c>{type:"text", text}</c> brings characters that
/// have no key there.</para>
///
/// <para><c>{type:"hold"}</c> comes four times a second while something is
/// down, and <c>{type:"letGo"}</c> when the page is left.</para>
/// </summary>
public static class PlayPageInput
{
    /// <summary>The longest text of one message, in UTF-16 units. A page cuts
    /// its text after 5,000 of them, which fit into a message of 32 KB whatever
    /// they are, and never between the two halves of a surrogate pair.</summary>
    public const int MostText = 16384;

    /// <summary>The longest way of a mouse in one message, in its own counts. The
    /// finest mice can make 100,000 in the 4 ms between two.</summary>
    private const int MostMotion = 1 << 20;

    /// <summary>Hands one message on. One that is none of these, or has
    /// something in it that cannot be, does nothing.</summary>
    public static void Give(JsonElement message, IPlayPageInput to)
    {
        if (to == null) return;
        switch (Text(message, "type"))
        {
            case "touch" when message.TryGetProperty("at", out var at) && at.ValueKind == JsonValueKind.Array:
                Span<PlayTouch> touches = stackalloc PlayTouch[PlayTouch.MostFingers];
                int count = 0;
                foreach (var one in at.EnumerateArray())
                {
                    if (count == touches.Length) break;
                    if (one.ValueKind != JsonValueKind.Array || one.GetArrayLength() != 4) continue;
                    if (Whole(one[0], 0, PlayTouch.MostFingers - 1) is { } finger && Whole(one[1], 0, (int)PlayTouchPhase.Cancel) is { } phase
                        && Whole(one[2], 0, ushort.MaxValue) is { } left && Whole(one[3], 0, ushort.MaxValue) is { } top)
                        touches[count++] = new PlayTouch(finger, (PlayTouchPhase)phase, left, top);
                }
                if (count == 0) return;
                to.Touch(touches[..count]);
                break;
            case "mouse" when Whole(message, "x", 0, ushort.MaxValue) is { } x && Whole(message, "y", 0, ushort.MaxValue) is { } y:
                to.Point(x, y);
                break;
            case "mouse" when Whole(message, "dx", -MostMotion, MostMotion) is { } right && Whole(message, "dy", -MostMotion, MostMotion) is { } down:
                to.Move(right, down);
                break;
            case "button" when Whole(message, "button", 0, 4) is { } button && On(message) is { } on:
                to.Apply(new PlayInputEvent(on ? PlayInputKind.ButtonDown : PlayInputKind.ButtonUp, false, (ushort)(button + 1), 0));
                break;
            // PlayInputEvent has 16 bits for a turn.
            case "wheel" when Whole(message, "x", short.MinValue, short.MaxValue) is { } sideways && Whole(message, "y", short.MinValue, short.MaxValue) is { } away:
                if (away != 0) to.Apply(new PlayInputEvent(PlayInputKind.Wheel, false, (ushort)away, 0));
                if (sideways != 0) to.Apply(new PlayInputEvent(PlayInputKind.WheelSideways, false, (ushort)sideways, 0));
                break;
            case "key" when Text(message, "code") is { } code && PlayKeyPlaces.Of(code) is not 0 and var place && On(message) is { } on:
                to.Apply(new PlayInputEvent(on ? PlayInputKind.KeyDown : PlayInputKind.KeyUp, place > 0xFF, 0, (ushort)(place & 0xFF)));
                break;
            case "text" when Text(message, "text") is { Length: > 0 and <= MostText } text:
                for (int i = 0; i < text.Length; i++)
                    // Windows ends a line with two of them, and it is one press of Enter.
                    if (text[i] != '\r' || i + 1 == text.Length || text[i + 1] != '\n')
                        to.Apply(new PlayInputEvent(PlayInputKind.Character, false, text[i], 0));
                break;
            case "hold": break;
            case "letGo": to.LetGo(); return;
            default: return;
        }
        // Each of its words says that the page is there.
        to.Hold();
    }

    /// <summary>One text of a message, or null for none. Half of a pair of
    /// surrogates makes it none.</summary>
    public static string Text(JsonElement message, string name)
    {
        if (!message.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.String) return null;
        try { return value.GetString(); }
        catch (InvalidOperationException) { return null; }
    }

    private static bool? On(JsonElement message)
        => message.TryGetProperty("on", out var on) && on.ValueKind is JsonValueKind.True or JsonValueKind.False ? on.ValueKind == JsonValueKind.True : null;

    private static int? Whole(JsonElement message, string name, int least, int most)
        => message.TryGetProperty(name, out var value) ? Whole(value, least, most) : null;

    private static int? Whole(JsonElement value, int least, int most)
        => value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out int n) && n >= least && n <= most ? n : null;
}
