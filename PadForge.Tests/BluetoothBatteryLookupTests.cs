using System;
using System.Collections.Generic;
using PadForge.Common.Input;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>A pad with a synthetic path is found among the present HID
    /// nodes once per device change, and every battery tick reads the
    /// property on the nodes found. The walks here are stand-ins, so no test
    /// reaches a real device.</summary>
    [Collection("DeviceChanges")]
    public class BluetoothBatteryLookupTests : IDisposable
    {
        private readonly Func<ushort, ushort, List<string>> _find = BluetoothBatteryService.FindIds;
        private readonly Func<int> _changes = BluetoothBatteryService.Changes;
        private readonly Func<string, int> _walk = BluetoothBatteryService.Walk;

        public void Dispose()
        {
            BluetoothBatteryService.FindIds = _find;
            BluetoothBatteryService.Changes = _changes;
            BluetoothBatteryService.Walk = _walk;
            BluetoothBatteryService.ResetForTest();
        }

        [Fact]
        public void TheNodesAreFoundOncePerDeviceChange_AndEveryTickReadsTheBattery()
        {
            BluetoothBatteryService.ResetForTest();
            int finds = 0, walks = 0, changes = 7, battery = 74;
            BluetoothBatteryService.FindIds = (vid, pid) =>
            {
                finds++;
                return new List<string> { "HID" + "/" + vid.ToString("X4") + pid.ToString("X4") };
            };
            BluetoothBatteryService.Changes = () => changes;
            BluetoothBatteryService.Walk = id => { walks++; return battery; };

            Assert.Equal(74, BluetoothBatteryService.TryGetPercent("XInput#0", 0x045E, 0x0B13));
            battery = 73;
            Assert.Equal(73, BluetoothBatteryService.TryGetPercent("XInput#0", 0x045E, 0x0B13));
            Assert.Equal(1, finds);
            Assert.Equal(2, walks);

            changes++;
            Assert.Equal(73, BluetoothBatteryService.TryGetPercent("XInput#0", 0x045E, 0x0B13));
            Assert.Equal(2, finds);

            Assert.Equal(73, BluetoothBatteryService.TryGetPercent("XInput#1", 0x054C, 0x0CE6));
            Assert.Equal(3, finds);
            Assert.Equal(4, walks);
        }
    }
}
