using System;
using System.Collections.Generic;
using System.Linq;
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

        private const string PadA = @"USB\VID_054C&PID_0268\TEST&PADS&A", PadB = @"USB\VID_054C&PID_0268\TEST&PADS&B",
            PadC = @"USB\VID_054C&PID_0268\TEST&PADS&C";

        /// <summary>Pads for BindInboxPads: which take the driver, which come
        /// up, and what was done to each.</summary>
        private sealed class Pads
        {
            internal readonly HashSet<string> Up = new();
            internal readonly List<string> Bound = new(), Cycled = new(), PutBack = new();
            internal string[] Refuse = { }, ComeUp = { }, ComeUpCycled = { };
            internal int Waited;

            internal bool Bind(bool automatic, params string[] ids) => Ds3DriverInstaller.BindInboxPads(ids, automatic,
                id =>
                {
                    Bound.Add(id);
                    if (Refuse.Contains(id)) return false;
                    if (ComeUp.Contains(id)) Up.Add(id);
                    return true;
                },
                Up.Contains,
                id =>
                {
                    Cycled.Add(id);
                    if (ComeUpCycled.Contains(id)) Up.Add(id);
                    return true;
                },
                PutBack.AddRange, ms => Waited += ms);
        }

        private static void WithPads(Action<Pads> body)
        {
            try { body(new Pads()); }
            finally { Ds3DriverInstaller.NoteInboxBind(new[] { PadA, PadB, PadC }, landed: true); }
        }

        /// <summary>A pad that does not take the driver keeps no other of its
        /// model from it: the others are bound and work, that one alone is
        /// held, and nobody waits for it.</summary>
        [Fact]
        public void APadThatFails_IsHeldAlone_AndTheOthersAreBound() => WithPads(pads =>
        {
            pads.Refuse = new[] { PadA };
            pads.ComeUp = new[] { PadB, PadC };
            Assert.True(pads.Bind(automatic: true, PadA, PadB, PadC));
            Assert.Equal(new[] { PadA, PadB, PadC }, pads.Bound);
            Assert.Equal(0, pads.Waited);
            Assert.Empty(pads.PutBack);
            Assert.True(Ds3DriverInstaller.InboxBindHeld(PadA));
            Assert.False(Ds3DriverInstaller.InboxBindHeld(PadB));
            Assert.False(Ds3DriverInstaller.InboxBindHeld(PadC));
        });

        /// <summary>The automatic bind leaves a held pad alone, and a Pair
        /// click tries it again. Neither touches a pad that works.</summary>
        [Fact]
        public void AHeldPad_IsTriedAgainByAPairClickAlone() => WithPads(pads =>
        {
            Ds3DriverInstaller.NoteInboxBind(new[] { PadA }, landed: false);
            pads.Up.Add(PadB);
            pads.ComeUp = new[] { PadA, PadC };
            Assert.True(pads.Bind(automatic: true, PadA, PadB, PadC));
            Assert.Equal(new[] { PadC }, pads.Bound);
            Assert.True(Ds3DriverInstaller.InboxBindHeld(PadA));

            pads.Bound.Clear();
            Assert.True(pads.Bind(automatic: false, PadA, PadB, PadC));
            Assert.Equal(new[] { PadA }, pads.Bound);
            Assert.False(Ds3DriverInstaller.InboxBindHeld(PadA));
        });

        /// <summary>Both took the driver and one never comes up: only that one
        /// has its port cycled, goes back to its own driver and is held. One
        /// that comes up after the cycle is bound. With no pad up the answer
        /// is false.</summary>
        [Fact]
        public void APadThatNeverComesUp_GoesBackAlone() => WithPads(pads =>
        {
            pads.ComeUp = new[] { PadA };
            pads.ComeUpCycled = new[] { PadC };
            Assert.True(pads.Bind(automatic: true, PadA, PadB, PadC));
            Assert.Equal(new[] { PadB, PadC }, pads.Cycled);
            Assert.Equal(new[] { PadB }, pads.PutBack);
            Assert.Equal(2 * 20 * 250, pads.Waited);
            Assert.False(Ds3DriverInstaller.InboxBindHeld(PadA));
            Assert.True(Ds3DriverInstaller.InboxBindHeld(PadB));
            Assert.False(Ds3DriverInstaller.InboxBindHeld(PadC));

            Assert.False(pads.Bind(automatic: false, PadB));
        });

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
