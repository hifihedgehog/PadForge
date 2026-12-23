using System.Text.Json;

namespace PadForge.Engine.RemotePlay;

/// <summary>Takes what somebody does at a page that shows this PC's
/// screen.</summary>
public interface IPlayPageInput
{
    /// <summary>What fingers did, all at one moment, with places in the
    /// picture.</summary>
    void Touch(ReadOnlySpan<PlayTouch> touches);

    /// <summary>What is down stays down.</summary>
    void Hold();

    /// <summary>Everything goes up.</summary>
    void LetGo();
}

/// <summary>
/// Reads what a page sends of it, in JSON text among its other messages:
///
/// <para><c>{type:"touch", at:[[finger, phase, x, y], …]}</c>, one message for
/// each moment, with the finger's number from 0 to 9, a
/// <see cref="PlayTouchPhase"/>, and its place from 0 to 65,535 across the
/// picture. <c>{type:"hold"}</c> comes four times a second while something is
/// down, and <c>{type:"letGo"}</c> when the page is left.</para>
/// </summary>
public static class PlayPageInput
{
    /// <summary>Hands one message on. One that is none of these does
    /// nothing.</summary>
    public static void Give(JsonElement message, IPlayPageInput to)
    {
        if (to == null || !message.TryGetProperty("type", out var type) || type.ValueKind != JsonValueKind.String) return;
        switch (type.GetString())
        {
            case "touch" when message.TryGetProperty("at", out var at) && at.ValueKind == JsonValueKind.Array:
                Span<PlayTouch> touches = stackalloc PlayTouch[PlayTouch.MostFingers];
                int count = 0;
                foreach (var one in at.EnumerateArray())
                {
                    if (count == touches.Length) break;
                    if (one.ValueKind != JsonValueKind.Array || one.GetArrayLength() != 4) continue;
                    if (Whole(one[0], PlayTouch.MostFingers - 1) is { } finger && Whole(one[1], (int)PlayTouchPhase.Cancel) is { } phase
                        && Whole(one[2], ushort.MaxValue) is { } x && Whole(one[3], ushort.MaxValue) is { } y)
                        touches[count++] = new PlayTouch(finger, (PlayTouchPhase)phase, x, y);
                }
                if (count > 0) to.Touch(touches[..count]);
                break;
            case "hold": to.Hold(); break;
            case "letGo": to.LetGo(); break;
        }
    }

    private static int? Whole(JsonElement value, int most)
        => value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out int n) && n >= 0 && n <= most ? n : null;
}
