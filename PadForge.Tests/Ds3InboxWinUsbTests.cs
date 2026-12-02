using System.Collections.Generic;
using PadForge.Services;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>
    /// A PC can refuse PadForge's own WinUSB package for its signature even
    /// with PadForge's certificate in the machine's Root and TrustedPublisher
    /// stores. The Surface Pro (ARM64, Memory integrity on) logged
    /// "Driver package catalog file certificate does not belong to Trusted
    /// Root Certificates, and Code Integrity is enforced" (0x800B0109) for
    /// every attempt, and the auto-bind offered the package again every 15 s
    /// for as long as the pad stayed plugged in. A DualShock 3 could not be
    /// paired there at all.
    /// </summary>
    [Collection(Ds3PackageRefusalCollection.Name)]
    public class Ds3InboxWinUsbTests
    {
        /// <summary>The two codes the refusal arrives as: the HRESULT from
        /// DiInstallDriver, and 265 (0x109, its code part), which is what
        /// UpdateDriverForPlugAndPlayDevices left in GetLastError on the
        /// Surface ("Forced WinUSB bind ... returned err=265").</summary>
        [Theory]
        [InlineData(unchecked((int)0x800B0109))]
        [InlineData(0x109)]
        [InlineData(unchecked((int)0x800B0100))]
        public void SignatureRefusal_IsRecognized(int err)
            => Assert.True(Ds3DriverInstaller.IsPackageRefusal(err));

        /// <summary>Anything else keeps today's path: the pad vanishing
        /// mid-bind, a busy installer, success.</summary>
        [Theory]
        [InlineData(0)]
        [InlineData(unchecked((int)0xE000020B))] // ERROR_NO_SUCH_DEVINST
        [InlineData(5)]
        [InlineData(1168)]
        public void OtherErrors_AreNotARefusal(int err)
            => Assert.False(Ds3DriverInstaller.IsPackageRefusal(err));

        /// <summary>Once refused, the package is not offered again in this
        /// run: Code Integrity does not change while PadForge runs.</summary>
        [Fact]
        public void ARefusal_IsRemembered_AndOtherErrorsAreNot()
        {
            Ds3DriverInstaller.ForgetPackageRefusal();
            try
            {
                Assert.False(Ds3DriverInstaller.NotePackageInstallError(unchecked((int)0xE000020B)));
                Assert.False(Ds3DriverInstaller.PackageRefused);
                Assert.True(Ds3DriverInstaller.NotePackageInstallError(0x109));
                Assert.True(Ds3DriverInstaller.PackageRefused);
                Assert.False(Ds3DriverInstaller.NotePackageInstallError(0));
                Assert.True(Ds3DriverInstaller.PackageRefused);
            }
            finally { Ds3DriverInstaller.ForgetPackageRefusal(); }
        }

        /// <summary>A node Windows' own WinUSB did not take is held from
        /// the auto-bind, which would otherwise drop the pad off its driver
        /// every 15 s, and a bind that lands releases it.</summary>
        [Fact]
        public void AFailedInboxBind_HoldsItsNodes_UntilOneLands()
        {
            const string a = @"USB\VID_054C&PID_0268\TEST&HELD&A", b = @"USB\VID_054C&PID_0268\TEST&HELD&B";
            try
            {
                Assert.False(Ds3DriverInstaller.InboxBindHeld(a));
                Ds3DriverInstaller.NoteInboxBind(new[] { a, b }, landed: false);
                Assert.True(Ds3DriverInstaller.InboxBindHeld(a.ToLowerInvariant()));
                Assert.True(Ds3DriverInstaller.InboxBindHeld(b));
                Ds3DriverInstaller.NoteInboxBind(new[] { a }, landed: true);
                Assert.False(Ds3DriverInstaller.InboxBindHeld(a));
                Assert.True(Ds3DriverInstaller.InboxBindHeld(b));
            }
            finally { Ds3DriverInstaller.NoteInboxBind(new[] { a, b }, landed: true); }
        }

        /// <summary>Only a node PadForge bound to Windows' own winusb.inf
        /// is the removal's to undo: not PadForge's package (an oem INF),
        /// not DsHidMini's driver, not a WinUSB node another program named.</summary>
        [Fact]
        public void TheRemoval_TakesOnlyPadForgesInboxBindings()
        {
            string[] ours = { "{b35924d6-3e16-4a9e-9782-5524a4b79bac}" };
            Assert.True(Ds3DriverInstaller.IsPadForgeInboxBinding("WINUSB", @"C:\WINDOWS\INF\winusb.inf", ours));
            Assert.True(Ds3DriverInstaller.IsPadForgeInboxBinding("WinUSB", "winusb.inf", ours));
            Assert.False(Ds3DriverInstaller.IsPadForgeInboxBinding("WINUSB", "oem98.inf", ours));
            Assert.False(Ds3DriverInstaller.IsPadForgeInboxBinding("WUDFRd", "oem40.inf", ours));
            Assert.False(Ds3DriverInstaller.IsPadForgeInboxBinding("HidUsb", "input.inf", ours));
            Assert.False(Ds3DriverInstaller.IsPadForgeInboxBinding("WINUSB", "winusb.inf", new[] { "{F72FE0D4-CBCB-407d-8814-9ED673D0DD6B}" }));
            Assert.False(Ds3DriverInstaller.IsPadForgeInboxBinding("WINUSB", "winusb.inf", null));
        }

        /// <summary>winusb.inf lists more than "WinUsb Device", and the ADB
        /// entry writes its own interface GUID over the one PadForge's reader
        /// looks for. The pick goes by hardware ID, never by position.</summary>
        [Fact]
        public void TheInboxPick_IsTheWinUsbDeviceEntry_WhereverItSits()
        {
            var listed = new List<string>
            {
                @"USB\Class_ff&SubClass_42&Prot_01",
                @"USB\Class_11&SubClass_00&Prot_00",
                @"USB\MS_COMP_WINUSB",
                @"USB\MS_COMP_VMREDIR",
            };
            Assert.Equal(2, Ds3DriverInstaller.PickInboxWinUsbDriver(listed));
            Assert.Equal(0, Ds3DriverInstaller.PickInboxWinUsbDriver(new List<string> { @"usb\ms_comp_winusb" }));
            Assert.Equal(-1, Ds3DriverInstaller.PickInboxWinUsbDriver(new List<string> { @"USB\Class_ff&SubClass_42&Prot_01", null }));
        }
    }

    /// <summary>The refusal is process state, so its tests never run beside
    /// each other.</summary>
    [CollectionDefinition(Name, DisableParallelization = true)]
    public class Ds3PackageRefusalCollection
    {
        public const string Name = "Ds3PackageRefusal";
    }
}
