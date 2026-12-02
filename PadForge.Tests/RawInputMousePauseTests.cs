using System;
using System.Collections.Generic;
using PadForge.Engine;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>
    /// The Raw Input listener stops taking the mice's input while nothing
    /// reads a mouse and takes it again when a reader appears. Only the mouse
    /// usage is registered or taken away, so the HID usages keep their
    /// arrival and removal notices. No test registers anything with Windows:
    /// the registration goes to a seam, and the fence refuses the real one.
    /// </summary>
    [Collection("SettingsManagerStatics")]
    public class RawInputMousePauseTests
    {
        private const uint RIDEV_REMOVE = 0x00000001;
        private const uint RIDEV_INPUTSINK = 0x00000100;
        private const ushort RI_MOUSE_LEFT_BUTTON_DOWN = 0x0001;
        private static readonly IntPtr Window = new(0x5A5A);
        private static readonly IntPtr Mouse = new(0x7701);

        private sealed class Registrations : IDisposable
        {
            public readonly List<(ushort Page, ushort Usage, uint Flags, IntPtr Window)> Calls = new();
            public int Answer;
            public readonly HashSet<int> Held = new();
            public IntPtr[] Mice = Array.Empty<IntPtr>();

            /// <summary>Pauses the mice and listens to them again.</summary>
            public void PauseAndResume()
            {
                RawInputListener.SetMouseListening(false);
                RawInputListener.ApplyMouseListening(Window);
                RawInputListener.SetMouseListening(true);
                RawInputListener.ApplyMouseListening(Window);
            }

            /// <summary>Lets go of every button PadForge's output is noted
            /// to hold, which another test may have left held.</summary>
            public static void ForgetOwnButtons()
            {
                for (int i = 0; i < 5; i++) RawInputListener.NoteOwnButton(i, down: false);
                PadForge.Engine.Common.OwnHidOutput.ResetForTests();
            }

            public Registrations()
            {
                ForgetOwnButtons();
                RawInputListener.SetMouseStateForTest(listening: true, registered: true);
                RawInputListener.ButtonHeldSeam = vk => Held.Contains(vk);
                RawInputListener.PresentMiceSeam = () => Mice;
                RawInputListener.MouseRegisterSeam = (page, usage, flags, window) =>
                {
                    Calls.Add((page, usage, flags, window));
                    return Answer;
                };
            }

            public void Dispose()
            {
                // A pause and resume with nothing held forgets the seeds.
                Answer = 0;
                Held.Clear();
                RawInputListener.SetMouseStateForTest(listening: true, registered: true);
                PauseAndResume();
                RawInputListener.MouseRegisterSeam = null;
                RawInputListener.ButtonHeldSeam = null;
                RawInputListener.PresentMiceSeam = null;
                RawInputListener.SetMouseStateForTest(listening: true, registered: false);
                ForgetOwnButtons();
            }
        }

        [Fact]
        public void NothingReadingAMouse_TakesTheMouseUsageAway_AndAReaderBringsItBack()
        {
            using var reg = new Registrations();

            RawInputListener.SetMouseListening(false);
            RawInputListener.ApplyMouseListening(Window);
            Assert.Equal(new[] { ((ushort)0x01, (ushort)0x02, RIDEV_REMOVE, IntPtr.Zero) }, reg.Calls);
            Assert.False(RawInputListener.MouseRegisteredForTest);

            // A second ask for the same state registers nothing.
            RawInputListener.ApplyMouseListening(Window);
            Assert.Single(reg.Calls);

            RawInputListener.SetMouseListening(true);
            RawInputListener.ApplyMouseListening(Window);
            Assert.Equal(((ushort)0x01, (ushort)0x02, RIDEV_INPUTSINK, Window), reg.Calls[1]);
            Assert.True(RawInputListener.MouseRegisteredForTest);
            Assert.Equal(2, reg.Calls.Count);
        }

        [Fact]
        public void APauseTouchesTheMouseUsageAlone_SoTheHidNoticesStay()
        {
            using var reg = new Registrations();
            RawInputListener.SetMouseListening(false);
            RawInputListener.ApplyMouseListening(Window);
            RawInputListener.SetMouseListening(true);
            RawInputListener.ApplyMouseListening(Window);

            // Never the consumer, joystick, game pad, multi-axis or keyboard
            // usages, which hold the RIDEV_DEVNOTIFY notices.
            Assert.All(reg.Calls, c => Assert.Equal(((ushort)0x01, (ushort)0x02), (c.Page, c.Usage)));

            // A removal notice that arrives while the mice are paused still
            // drops what its handle held.
            var freed = new List<IntPtr>();
            var handle = new IntPtr(0x6601);
            var preparsed = new IntPtr(0x4242);
            RawInputListener.ConsumerFreeSeam = p => freed.Add(p);
            try
            {
                RawInputListener.SetMouseListening(false);
                RawInputListener.ApplyMouseListening(Window);
                RawInputListener.PutConsumerPreparsedForTest(handle, preparsed);
                RawInputListener.OnDeviceChange(2, handle);
                Assert.Equal(new[] { preparsed }, freed);
                Assert.False(RawInputListener.HasConsumerPreparsedForTest(handle));
            }
            finally
            {
                RawInputListener.ConsumerFreeSeam = null;
            }
        }

        [Fact]
        public void AButtonReleasedWhileTheMiceWerePaused_IsUpWhenTheyResume()
        {
            using var reg = new Registrations();
            var buttons = new bool[5];
            try
            {
                RawInputListener.ApplyMouseRecord(Mouse, 0, RI_MOUSE_LEFT_BUTTON_DOWN, 0, 0, 0, 0);
                RawInputListener.GetMouseButtons(Mouse, buttons);
                Assert.True(buttons[0]);

                RawInputListener.SetMouseListening(false);
                RawInputListener.ApplyMouseListening(Window);
                RawInputListener.SetMouseListening(true);
                RawInputListener.ApplyMouseListening(Window);

                RawInputListener.GetMouseButtons(Mouse, buttons);
                Assert.False(buttons[0]);
                RawInputListener.GetMouseButtons(RawInputListener.AggregateMouseHandle, buttons);
                Assert.False(buttons[0]);
            }
            finally
            {
                RawInputListener.ApplyMouseRecord(Mouse, 0, 0x0002, 0, 0, 0, 0);
            }
        }

        private const int VK_LBUTTON = 0x01, VK_RBUTTON = 0x02, VK_MBUTTON = 0x04, VK_XBUTTON1 = 0x05, VK_XBUTTON2 = 0x06;
        private const ushort RI_MOUSE_RIGHT_BUTTON_UP = 0x0008;

        private static bool[] Buttons(IntPtr device)
        {
            var dest = new bool[5];
            RawInputListener.GetMouseButtons(device, dest);
            return dest;
        }

        [Fact]
        public void ButtonsHeldWhenTheMiceResume_ReadHeld_OnTheOneMouseAndTheMerged()
        {
            using var reg = new Registrations();
            reg.Mice = new[] { Mouse };
            reg.Held.Add(VK_RBUTTON);
            reg.Held.Add(VK_XBUTTON2);
            reg.PauseAndResume();

            // Left, middle, right, X1, X2.
            var expected = new[] { false, false, true, false, true };
            Assert.Equal(expected, Buttons(Mouse));
            Assert.Equal(expected, Buttons(RawInputListener.AggregateMouseHandle));

            // The release lets the button go on both.
            RawInputListener.ApplyMouseRecord(Mouse, 0, RI_MOUSE_RIGHT_BUTTON_UP, 0, 0, 0, 0);
            Assert.False(Buttons(Mouse)[2]);
            Assert.False(Buttons(RawInputListener.AggregateMouseHandle)[2]);
            Assert.True(Buttons(Mouse)[4]);
        }

        [Fact]
        public void EveryButtonKey_SeedsItsOwnButton()
        {
            using var reg = new Registrations();
            reg.Mice = new[] { Mouse };
            int[] keys = { VK_LBUTTON, VK_MBUTTON, VK_RBUTTON, VK_XBUTTON1, VK_XBUTTON2 };
            for (int i = 0; i < keys.Length; i++)
            {
                reg.Held.Clear();
                reg.Held.Add(keys[i]);
                reg.PauseAndResume();
                var buttons = Buttons(RawInputListener.AggregateMouseHandle);
                for (int b = 0; b < 5; b++) Assert.Equal(b == i, buttons[b]);
            }
        }

        [Fact]
        public void WithTwoMice_TheHeldButtonsReadOnTheMergedMouseAlone()
        {
            using var reg = new Registrations();
            var other = new IntPtr(0x7702);
            reg.Mice = new[] { Mouse, other };
            reg.Held.Add(VK_LBUTTON);
            reg.PauseAndResume();
            Assert.True(Buttons(RawInputListener.AggregateMouseHandle)[0]);
            Assert.False(Buttons(Mouse)[0]);
            Assert.False(Buttons(other)[0]);
        }

        [Fact]
        public void PadForgesOwnRelease_LetsASeededButtonGo()
        {
            using var reg = new Registrations();
            reg.Mice = new[] { Mouse };
            reg.Held.Add(VK_RBUTTON);
            reg.PauseAndResume();
            Assert.True(Buttons(RawInputListener.AggregateMouseHandle)[2]);

            // PadForge's own output, which the merged mouse never reads, held
            // at the resume and released after.
            RawInputListener.ApplyMouseRecord(IntPtr.Zero, 0, RI_MOUSE_RIGHT_BUTTON_UP, 0, 0, 0,
                PadForge.Engine.Common.InputHookManager.OutputTagValue);
            Assert.False(Buttons(RawInputListener.AggregateMouseHandle)[2]);
            Assert.False(Buttons(Mouse)[2]);
        }

        [Fact]
        public void APauseForgetsTheSeededButtons()
        {
            using var reg = new Registrations();
            reg.Mice = new[] { Mouse };
            reg.Held.Add(VK_LBUTTON);
            reg.PauseAndResume();
            RawInputListener.SetMouseListening(false);
            RawInputListener.ApplyMouseListening(Window);
            Assert.False(Buttons(RawInputListener.AggregateMouseHandle)[0]);
            Assert.False(Buttons(Mouse)[0]);
        }

        [Fact]
        public void AClickPadForgeHoldsAtTheResume_ReadsUp_AndAMouseButtonHeldStillReadsHeld()
        {
            using var reg = new Registrations();
            reg.Mice = new[] { Mouse };
            try
            {
                // A gamepad button mapped to Left Click holds it, and the
                // user holds the mouse's right button.
                RawInputListener.NoteOwnButton(0, down: true);
                reg.Held.Add(VK_LBUTTON);
                reg.Held.Add(VK_RBUTTON);
                reg.PauseAndResume();

                Assert.False(Buttons(RawInputListener.AggregateMouseHandle)[0]);
                Assert.False(Buttons(Mouse)[0]);
                Assert.True(Buttons(RawInputListener.AggregateMouseHandle)[2]);
                Assert.True(Buttons(Mouse)[2]);
            }
            finally
            {
                RawInputListener.NoteOwnButton(0, down: false);
            }
        }

        [Fact]
        public void AClickQueuedAsPadForgesOutput_ReadsUpAtTheResume_UntilItsReleaseIsQueued()
        {
            using var reg = new Registrations();
            reg.Mice = new[] { Mouse };
            try
            {
                reg.Held.Add(VK_LBUTTON);
                PadForge.Common.Input.InputManager.QueueMouseButtonOutput(0x0002, 0, PadForge.Common.Input.OutputCause.Own);
                PadForge.Common.Input.InputManager.FlushPendingInput();
                reg.PauseAndResume();
                Assert.False(Buttons(RawInputListener.AggregateMouseHandle)[0]);

                // Released by the output, the left button held now is the user's.
                PadForge.Common.Input.InputManager.QueueMouseButtonOutput(0x0004, 0, PadForge.Common.Input.OutputCause.Own);
                PadForge.Common.Input.InputManager.FlushPendingInput();
                reg.PauseAndResume();
                Assert.True(Buttons(RawInputListener.AggregateMouseHandle)[0]);
            }
            finally
            {
                Registrations.ForgetOwnButtons();
            }
        }

        [Fact]
        public void AClickAVirtualHidMouseHoldsAtTheResume_ReadsUp()
        {
            using var reg = new Registrations();
            reg.Mice = new[] { Mouse };
            try
            {
                PadForge.Engine.Common.OwnHidOutput.NoteButton(2, down: true);
                reg.Held.Add(VK_RBUTTON);
                reg.PauseAndResume();
                Assert.False(Buttons(RawInputListener.AggregateMouseHandle)[2]);
                Assert.False(Buttons(Mouse)[2]);
            }
            finally
            {
                Registrations.ForgetOwnButtons();
            }
        }

        [Fact]
        public void ARefusedChange_KeepsTheRegistrationItHad()
        {
            using var reg = new Registrations { Answer = 87 };
            RawInputListener.SetMouseListening(false);
            RawInputListener.ApplyMouseListening(Window);
            Assert.True(RawInputListener.MouseRegisteredForTest);
        }

        [Fact]
        public void ARefusedResume_IsTriedAgain_AtTheNextAskToListen()
        {
            using var reg = new Registrations();
            // The pump takes each posted ask at once.
            RawInputListener.MouseListenPostSeam = () => RawInputListener.ApplyMouseListening(Window);
            try
            {
                RawInputListener.SetMouseListening(false);
                Assert.False(RawInputListener.MouseRegisteredForTest);

                // Windows refuses the resume once.
                reg.Answer = 87;
                RawInputListener.SetMouseListening(true);
                Assert.False(RawInputListener.MouseRegisteredForTest);

                // The next ask registers the mice.
                reg.Answer = 0;
                RawInputListener.SetMouseListening(true);
                Assert.Equal(((ushort)0x01, (ushort)0x02, RIDEV_INPUTSINK, Window), reg.Calls[^1]);
                Assert.True(RawInputListener.MouseRegisteredForTest);
            }
            finally
            {
                RawInputListener.MouseListenPostSeam = null;
            }
        }

        [Fact]
        public void TheTestHostRefusesTheRealRegistration()
        {
            Assert.True(RawInputListener.OffLimitsForTest);
        }
    }
}
