namespace PadForge.Engine.RemotePlay;

/// <summary>What a finger on the picture does. The numbers go over the
/// network.</summary>
public enum PlayTouchPhase : byte
{
    Down = 0, Move = 1, Up = 2,
    /// <summary>It ends without having touched anything: a tap it began is
    /// none.</summary>
    Cancel = 3,
}

/// <param name="Finger">Its number on that device, 0 to 9.</param>
/// <param name="X">Its place in the picture: 0 at the left edge, 65,535 at the
/// right one.</param>
/// <param name="Y">The same from the top to the bottom.</param>
public readonly record struct PlayTouch(int Finger, PlayTouchPhase Phase, int X, int Y)
{
    /// <summary>The most fingers a device has, and Windows takes at
    /// once.</summary>
    public const int MostFingers = 10;
}
