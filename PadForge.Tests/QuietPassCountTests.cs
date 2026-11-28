using System;
using System.Reflection;
using PadForge.Common.Input;
using PadForge.Engine;
using PadForge.Engine.Data;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>
    /// The bench count of quiet passes (PADFORGE_DIAG): over the Read step's
    /// real device loop, which passes found every device's snapshot the same
    /// as on the pass before, whole and beyond the motion sensors, and how
    /// often each device changed.
    /// </summary>
    [Collection("SettingsManagerStatics")]
    public class QuietPassCountTests
    {
        private static (UserDevice Row, WebControllerDevice Pad) Pad(ushort vid, ushort pid)
        {
            var wrapper = new WebControllerDevice(Guid.NewGuid().ToString(), "Quiet probe");
            wrapper.SetConnected(true);
            var row = new UserDevice
            {
                InstanceGuid = Guid.NewGuid(), Device = wrapper, InputState = new CustomInputState(),
                IsOnline = true, CapType = InputDeviceType.Gamepad, VendorId = vid, ProdId = pid, InstanceName = "Quiet probe",
            };
            return (row, wrapper);
        }

        private static void WithEngine(Action<InputManager, Action> body)
        {
            var devices = SettingsManager.UserDevices;
            var settings = SettingsManager.UserSettings;
            var created = SettingsManager.SlotCreated;
            try
            {
                SettingsManager.UserDevices = new DeviceCollection();
                SettingsManager.UserSettings = new SettingsCollection();
                SettingsManager.SlotCreated = new bool[InputManager.MaxPads];
                var im = new InputManager();
                var read = (Action)Delegate.CreateDelegate(typeof(Action), im,
                    typeof(InputManager).GetMethod("UpdateInputStates", BindingFlags.NonPublic | BindingFlags.Instance));
                body(im, read);
            }
            finally
            {
                SettingsManager.UserDevices = devices;
                SettingsManager.UserSettings = settings;
                SettingsManager.SlotCreated = created;
            }
        }

        [Fact]
        public void UnarmedTheReadStepCountsNothing()
            => WithEngine((im, read) =>
            {
                im.QuietCountForTest = null;
                SettingsManager.UserDevices.Items.Add(Pad(0x054C, 0x0CE6).Row);
                read();
                Assert.Null(im.QuietCountForTest);
            });

        [Fact]
        public void PassesCountWholeAndBeyondTheSensors_AndPerDevice()
            => WithEngine((im, read) =>
            {
                var count = new InputManager.QuietPassCount();
                im.QuietCountForTest = count;
                var (rowA, padA) = Pad(0x054C, 0x0CE6);
                var (rowB, padB) = Pad(0x045E, 0x0B13);
                SettingsManager.UserDevices.Items.Add(rowA);
                SettingsManager.UserDevices.Items.Add(rowB);
                SettingsManager.UserSettings.Items.Add(new UserSetting { InstanceGuid = rowA.InstanceGuid, MapTo = 0 });
                SettingsManager.UserSettings.Items.Add(new UserSetting { InstanceGuid = rowA.InstanceGuid, MapTo = 2 });

                // Both come on the first pass, then nothing moves.
                for (int i = 0; i < 3; i++) read();
                Assert.Equal((3L, 2L, 2L), count.Window);
                Assert.Equal((1L, 1L), count.DeviceCounts(rowA.InstanceGuid));
                Assert.Equal((1L, 1L), count.DeviceCounts(rowB.InstanceGuid));

                // A button: changed both ways, on its pass alone.
                padA.UpdateButton(0, true);
                read();
                read();
                Assert.Equal((5L, 3L, 3L), count.Window);
                Assert.Equal((2L, 2L), count.DeviceCounts(rowA.InstanceGuid));

                // Motion alone: changed whole, the same beyond the sensors.
                padB.UpdateMotion(0.5f, 0f, 0f, 0f, 9.8f, 0f);
                read();
                Assert.Equal((6L, 3L, 4L), count.Window);
                Assert.Equal((2L, 1L), count.DeviceCounts(rowB.InstanceGuid));

                // A device that goes makes its pass a changed one, and the
                // passes after it are quiet again.
                rowA.IsOnline = false;
                read();
                read();
                Assert.Equal((8L, 4L, 5L), count.Window);

                // And so does one that comes back.
                rowA.IsOnline = true;
                read();
                Assert.Equal((9L, 4L, 5L), count.Window);
                Assert.Equal((3L, 3L), count.DeviceCounts(rowA.InstanceGuid));

                string word = count.Word(out string detail);
                Assert.Equal(" same=4/5/9,top=054C:0CE6=3/3", word);
                Assert.Matches(@"^QUIET passes=9 cost=[0-9.]+us reads=[0-9.]+us parts pre=[0-9.]+ gather=[0-9.]+ holds=[0-9.]+ derived=[0-9.]+ post=[0-9.]+ remote=[0-9.]+ gyro=[0-9.]+ route=[0-9.]+ mirror=[0-9.]+ motion=[0-9.]+ rowsetup=[0-9.]+ gamepad=[0-9.]+ lanes=[0-9.]+ rows=[0-9.]+ combine=[0-9.]+ causes=[0-9.]+ macros=[0-9.]+ osk=[0-9.]+ hooks=[0-9.]+ subs travel=[0-9.]+ bass=[0-9.]+ vib=[0-9.]+ gatekey=[0-9.]+ list=[0-9.]+ drain=[0-9.]+ publish=[0-9.]+ tilt=[0-9.]+ idle=[0-9.]+ gestures=[0-9.]+ menus=[0-9.]+ pulls=[0-9.]+ feedback=[0-9.]+ late=[0-9.]+ memo=[0-9.]+ consumed=[0-9.]+ frame=[0-9.]+ skips=[0-9.]+ players=[0-9.]+ audio=[0-9.]+ assign=[0-9.]+ \| ", detail);
                Assert.Contains("| 054C:0CE6 \"Quiet probe\" slots=0+2 changed=3/3 | 045E:0B13 \"Quiet probe\" slots=- changed=2/1", detail);

                // The next window starts from nothing.
                Assert.Equal((0L, 0L, 0L), count.Window);
                read();
                Assert.Equal((1L, 1L, 1L), count.Window);
            });

        [Fact]
        public void TwoDevicesOfOneModelGetTwoIds()
            => WithEngine((im, read) =>
            {
                var count = new InputManager.QuietPassCount();
                im.QuietCountForTest = count;
                var (rowA, _) = Pad(0x054C, 0x0CE6);
                var (rowB, _) = Pad(0x054C, 0x0CE6);
                SettingsManager.UserDevices.Items.Add(rowA);
                SettingsManager.UserDevices.Items.Add(rowB);
                read();
                count.Word(out string detail);
                Assert.Contains("| 054C:0CE6 \"", detail);
                Assert.Contains("| 054C:0CE6/" + rowB.InstanceGuid.ToString("N").Substring(0, 8) + " \"", detail);
            });

        [Fact]
        public void AWindowWithNoPassSaysNothing()
        {
            var count = new InputManager.QuietPassCount();
            Assert.Equal(string.Empty, count.Word(out string detail));
            Assert.Null(detail);
        }
    }
}
