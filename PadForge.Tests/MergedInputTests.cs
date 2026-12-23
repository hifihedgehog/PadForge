using System;
using System.Collections.Generic;
using PadForge.Engine;
using PadForge.Engine.Common;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>What "All Mice (Merged)" reads: the motion and wheels since the
    /// last read, and the buttons down.</summary>
    internal static class AllMice
    {
        public static (int Dx, int Dy, int Wheel, int WheelH, bool[] Buttons) Read()
        {
            var mice = RawInputListener.AggregateMouseHandle;
            RawInputListener.ConsumeMouseDelta(mice, out int dx, out int dy);
            var buttons = new bool[5];
            RawInputListener.GetMouseButtons(mice, buttons);
            return (dx, dy, RawInputListener.ConsumeMouseScroll(mice), RawInputListener.ConsumeMouseScrollH(mice), buttons);
        }
    }

    /// <summary>
    /// The part a device has in "All Keyboards" and "All Mice" while PadForge
    /// reads it without Raw Input. The rows that have one are tested with
    /// their own lanes (WinUsbKeyboardLaneTests, TouchSenseMiceLaneTests,
    /// TouchpadMouseRowTests).
    /// </summary>
    [Collection("SettingsManagerStatics")]
    public class MergedInputTests
    {
        [Fact]
        public void AMouse_CountsFromItsJoinToItsLeave_AndOnce()
        {
            var one = MergedInput.Mouse();
            var two = MergedInput.Mouse();
            try
            {
                AllMice.Read();
                var before = RawInputListener.MouseTotals();
                one.Report(9, 9, 9, 9, 0x1F);
                var all = AllMice.Read();
                Assert.Equal((0, 0, 0, 0), (all.Dx, all.Dy, all.Wheel, all.WheelH));
                Assert.DoesNotContain(true, all.Buttons);

                one.Join();
                one.Join();
                two.Join();
                one.Report(1, 2, 3, 4, 0x01 | 0x08);
                two.Report(10, 20, 30, 40, 0x04 | 0x10);
                all = AllMice.Read();
                Assert.Equal((11, 22, 33, 44), (all.Dx, all.Dy, all.Wheel, all.WheelH));
                Assert.Equal(new[] { true, true, false, true, true }, all.Buttons);
                // The Preview reads the running totals, which nothing takes from.
                var after = RawInputListener.MouseTotals();
                Assert.Equal((11L, 22L, 33L, 44L),
                    (after.x - before.x, after.y - before.y, after.wheel - before.wheel, after.wheelH - before.wheelH));

                // A leave drops the one mouse, joined twice or not.
                one.Leave();
                one.Report(5, 5, 5, 5, 0x01);
                all = AllMice.Read();
                Assert.Equal((0, 0, 0, 0), (all.Dx, all.Dy, all.Wheel, all.WheelH));
                Assert.Equal(new[] { false, true, false, false, true }, all.Buttons);
            }
            finally
            {
                one.Leave();
                two.Leave();
            }
            Assert.DoesNotContain(true, AllMice.Read().Buttons);
        }

        /// <summary>A key or button the hook holds back is read from the
        /// hook, which sees no device PadForge reads without Windows. What
        /// those hold stays down on "All Keyboards" and "All Mice" once the
        /// hook has eaten one of another device's. Before, it read released
        /// from then on.</summary>
        [Fact]
        public void WhatAMemberHolds_StaysDown_OnceTheHookHasEatenOne()
        {
            const int VkA = 0x41, VkB = 0x42, Left = 0, Right = 2;
            var allKeyboards = new SdlKeyboardWrapper();
            allKeyboards.Open(new RawInputListener.DeviceInfo
            {
                Handle = RawInputListener.AggregateKeyboardHandle, Name = "All Keyboards (Merged)", DevicePath = "aggregate://keyboards",
            });
            var allMice = new SdlMouseWrapper();
            allMice.UpdateHandle(RawInputListener.AggregateMouseHandle);
            var keys = new bool[256];
            var keyboard = MergedInput.Keyboard(keys);
            var mouse = MergedInput.Mouse();

            using var hook = new InputHookManager();         // no hook starts in the test host
            bool paused = InputHookManager.ConsumePaused;
            InputHookManager.ConsumePaused = false;          // as while the engine evaluates
            hook.SetSuppressedKeys(new HashSet<int> { VkA, VkB });
            hook.SetSuppressedMouseButtons(new HashSet<int> { Left, Right });
            keyboard.Join();
            mouse.Join();
            try
            {
                keys[VkA] = true;
                mouse.Report(0, 0, 0, 0, 0x01);
                foreach (bool down in new[] { true, false })
                {
                    Assert.True(InputHookManager.HandleKeyboardEvent(VkB, 0x30, 0, IntPtr.Zero, down));
                    Assert.True(InputHookManager.HandleMouseButton(Right, down, IntPtr.Zero, 0));
                }
                Assert.True(allKeyboards.GetCurrentState().Buttons[VkA]);
                Assert.False(allKeyboards.GetCurrentState().Buttons[VkB]);
                Assert.True(allMice.GetCurrentState().Buttons[Left]);
                Assert.False(allMice.GetCurrentState().Buttons[Right]);

                // Let go, they read released.
                keys[VkA] = false;
                mouse.Report(0, 0, 0, 0, 0);
                Assert.False(allKeyboards.GetCurrentState().Buttons[VkA]);
                Assert.False(allMice.GetCurrentState().Buttons[Left]);
            }
            finally
            {
                keyboard.Leave();
                mouse.Leave();
                hook.SetSuppressedKeys(new HashSet<int>());
                hook.SetSuppressedMouseButtons(new HashSet<int>());
                InputHookManager.ConsumePaused = paused;
            }
        }
    }
}
