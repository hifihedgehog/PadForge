using System;
using PadForge.Common.Input;
using PadForge.Engine;
using Xunit;

namespace PadForge.Tests;

/// <summary>
/// The Input Reactive overlay flashes when a bit of the slot's button mask
/// comes on. Only an Xbox or PlayStation controller fills the gamepad's mask,
/// so a press on any other type never flashed.
/// </summary>
public sealed class InputReactiveButtonsTests
{
    private const int Slot = 2;

    [Theory]
    [InlineData(VirtualControllerType.Nintendo)]
    [InlineData(VirtualControllerType.Extended)]
    [InlineData(VirtualControllerType.KeyboardMouse)]
    [InlineData(VirtualControllerType.Midi)]
    [InlineData(VirtualControllerType.Vr)]
    public void EveryPressPutsABitOnAndNoReleaseDoes(VirtualControllerType type)
    {
        using var manager = new InputManager();
        manager.SlotControllerTypes[Slot] = type;
        ref var raw = ref manager.CombinedRawHidStates[Slot];
        raw = RawHidState.Create(6, 40, 1);
        raw.Povs[0] = -1;
        manager.CombinedMidiRawStates[Slot] = MidiRawState.Create(2, 128);

        void Key(int code, bool down)
        {
            ref var kbm = ref manager.CombinedKbmRawStates[Slot];
            ref ulong word = ref (code < 64 ? ref kbm.Keys0 : ref code < 128 ? ref kbm.Keys1 : ref kbm.Keys2);
            word = down ? word | 1UL << code % 64 : word & ~(1UL << code % 64);
        }
        // The second and the third of each share a bit with an earlier one.
        Action<bool>[] buttons = type switch
        {
            VirtualControllerType.KeyboardMouse => new Action<bool>[]
            {
                down => Key('X', down), down => Key(0xA0, down), down => Key('W', down),
                down => manager.CombinedKbmRawStates[Slot].MouseButtons = (byte)(down ? 1 : 0),
            },
            VirtualControllerType.Midi => new Action<bool>[]
            {
                down => manager.CombinedMidiRawStates[Slot].Notes[36] = down, down => manager.CombinedMidiRawStates[Slot].Notes[60] = down,
                down => manager.CombinedMidiRawStates[Slot].Notes[84] = down,
            },
            VirtualControllerType.Vr => new Action<bool>[]
            {
                down => manager.CombinedVrRawStates[Slot].Left.Buttons = (byte)(down ? 2 : 0),
                down => manager.CombinedVrRawStates[Slot].Right.Buttons = (byte)(down ? 2 : 0),
            },
            _ => new Action<bool>[]
            {
                down => manager.CombinedRawHidStates[Slot].SetButton(1, down), down => manager.CombinedRawHidStates[Slot].SetButton(25, down),
                down => manager.CombinedRawHidStates[Slot].Povs[0] = down ? 0 : -1,
                down => manager.CombinedRawHidStates[Slot].Povs[0] = down ? 4500 : 0,
            },
        };
        uint before = manager.HeldRawButtons(Slot);
        Assert.Equal(0u, before);
        foreach (bool down in new[] { true, false })
        {
            if (!down) Array.Reverse(buttons);
            foreach (var button in buttons)
            {
                button(down);
                uint now = manager.HeldRawButtons(Slot);
                Assert.Equal(down, (now & ~before) != 0);
                before = now;
            }
        }
        Assert.Equal(0u, before);
    }

    /// <summary>A finger that rests on a VR button presses nothing.</summary>
    [Fact]
    public void AVrTouchIsNoPress()
    {
        using var manager = new InputManager();
        manager.SlotControllerTypes[Slot] = VirtualControllerType.Vr;
        manager.CombinedVrRawStates[Slot].Left.Buttons = 0x14;
        manager.CombinedVrRawStates[Slot].Right.Buttons = 0x14;
        Assert.Equal(0u, manager.HeldRawButtons(Slot));
    }
}
