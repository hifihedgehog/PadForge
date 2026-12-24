using System.Collections.Generic;
using PadForge.Services;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>
    /// The vendor package is signed with the same per-machine certificate as
    /// the DualShock 3's, so a PC that enforces Code Integrity (the ARM64
    /// Surface Pro, Memory integrity on) refuses it the same way. The
    /// auto-bind then offered the refused package to each vendor controller
    /// three times, 30 s apart, and the controller stayed dead.
    /// </summary>
    [Collection(Ds3PackageRefusalCollection.Name)]
    public class VendorInboxWinUsbTests
    {
        private static readonly VendorUsbDriverInstaller.BindPlan Pad =
            new(@"USB\VID_057E&PID_0337", "Wii U GameCube adapter");

        private static readonly VendorUsbDriverInstaller.BindPlan Receiver =
            new(@"USB\VID_045E&PID_0291", "Xbox 360 Wireless Receiver for Windows", VendorUsbDriverInstaller.BindDriver.Xusb22);

        private static VendorUsbDriverInstaller.UsbNode Node(string id, string service = "")
            => new(id, 0x057E, 0x0337, -1, service, new[] { @"USB\VID_057E&PID_0337" }, new string[0]);

        /// <summary>Before any refusal every bind takes the package, as
        /// before. After one, a WinUSB bind goes to Windows' own WinUSB and
        /// the package is never offered again.</summary>
        [Fact]
        public void ARefusal_SendsAWinUsbBind_ToWindowsOwnWinUsb()
        {
            Assert.Equal(VendorUsbDriverInstaller.BindRoute.Package, VendorUsbDriverInstaller.RouteFor(Pad, null, false));
            Assert.Equal(VendorUsbDriverInstaller.BindRoute.Package, VendorUsbDriverInstaller.RouteFor(Receiver, null, false));
            Assert.Equal(VendorUsbDriverInstaller.BindRoute.Inbox, VendorUsbDriverInstaller.RouteFor(Pad, null, true));
            Assert.Equal(VendorUsbDriverInstaller.BindRoute.Inbox,
                VendorUsbDriverInstaller.RouteFor(Pad, VendorUsbDriverInstaller.OptInKind.TouchSenseMouse, true));
        }

        /// <summary>No inbox route where none gives the device back or does
        /// the job: xusb22.inf names none of these IDs, and a taken keyboard
        /// or mouse is given back by removing PadForge's package.</summary>
        [Theory]
        [InlineData(-1, true)]
        [InlineData((int)VendorUsbDriverInstaller.OptInKind.Keyboard, false)]
        [InlineData((int)VendorUsbDriverInstaller.OptInKind.Mouse, false)]
        public void ARefusal_LeavesNoRoute_WhereTheInboxDriverCannotStandIn(int kind, bool xusb)
            => Assert.Equal(VendorUsbDriverInstaller.BindRoute.None,
                VendorUsbDriverInstaller.RouteFor(xusb ? Receiver : Pad,
                    kind < 0 ? null : (VendorUsbDriverInstaller.OptInKind)kind, true));

        /// <summary>The auto-bind leaves a node with no route, or one whose
        /// inbox bind failed this run, and owes it nothing.</summary>
        [Fact]
        public void TheAutoBind_LeavesHeldNodes_AndPlansWithNoRoute()
        {
            const string id = @"USB\VID_057E&PID_0337\VU-TEST-1";
            var node = Node(id);
            try
            {
                Assert.False(VendorUsbDriverInstaller.AutoBindLeaves(node, Pad, false));
                Assert.False(VendorUsbDriverInstaller.AutoBindLeaves(node, Pad, true));
                Assert.True(VendorUsbDriverInstaller.AutoBindLeaves(node, Receiver, true));
                Assert.False(VendorUsbDriverInstaller.AutoBindLeaves(node, Receiver, false));

                Ds3DriverInstaller.NoteInboxBind(new[] { id }, landed: false);
                Assert.True(VendorUsbDriverInstaller.AutoBindLeaves(node, Pad, true));
            }
            finally { Ds3DriverInstaller.NoteInboxBind(new[] { id }, landed: true); }
        }

        /// <summary>A node the inbox driver does not take stops the bind:
        /// every node goes back to its own driver, and that one is held. The
        /// other controllers of the model are offered a bind again.</summary>
        [Fact]
        public void AFailedInboxBind_PutsEveryNodeBack_AndHoldsTheOneThatFailed()
        {
            const string a = @"USB\VID_057E&PID_0337\VU-TEST-A", b = @"USB\VID_057E&PID_0337\VU-TEST-B";
            var bound = new List<string>();
            var putBack = new List<string>();
            bool asked = false;
            try
            {
                string failed = VendorUsbDriverInstaller.BindInbox(a, new[] { a, b },
                    id => { bound.Add(id); return id == a; },
                    () => { asked = true; return true; },
                    putBack.Add, _ => { });
                Assert.Equal(b, failed);
                Assert.False(asked);
                Assert.Equal(new[] { a, b }, bound);
                Assert.Equal(new[] { a, b }, putBack);
                Assert.False(Ds3DriverInstaller.InboxBindHeld(a));
                Assert.True(Ds3DriverInstaller.InboxBindHeld(b));

                // Both took the driver, and the one asked for never came up.
                Ds3DriverInstaller.NoteInboxBind(new[] { b }, landed: true);
                Assert.Equal(a, VendorUsbDriverInstaller.BindInbox(a, new[] { a, b }, _ => true, () => false, _ => { }, _ => { }));
                Assert.True(Ds3DriverInstaller.InboxBindHeld(a));
                Assert.False(Ds3DriverInstaller.InboxBindHeld(b));
            }
            finally { Ds3DriverInstaller.NoteInboxBind(new[] { a, b }, landed: true); }
        }

        /// <summary>Bound but never active: the same as a node that did not
        /// take. Landed: nothing is put back and the hold is released.</summary>
        [Fact]
        public void AnInboxBind_IsDoneOnlyWhenItLands()
        {
            const string a = @"USB\VID_057E&PID_0337\VU-TEST-2";
            var putBack = new List<string>();
            try
            {
                Assert.Equal(a, VendorUsbDriverInstaller.BindInbox(a, new[] { a }, _ => true, () => false, putBack.Add, _ => { }));
                Assert.Equal(new[] { a }, putBack);
                Assert.True(Ds3DriverInstaller.InboxBindHeld(a));

                putBack.Clear();
                Assert.Null(VendorUsbDriverInstaller.BindInbox(a, new[] { a }, _ => true, () => true, putBack.Add, _ => { }));
                Assert.Empty(putBack);
                Assert.False(Ds3DriverInstaller.InboxBindHeld(a));
            }
            finally { Ds3DriverInstaller.NoteInboxBind(new[] { a }, landed: true); }
        }

        /// <summary>A second controller of a model whose first one is held:
        /// the bind takes the second alone. A click on the held one takes
        /// both.</summary>
        [Fact]
        public void ABindForOneController_LeavesAHeldOneOfItsModelAlone()
        {
            const string a = @"USB\VID_057E&PID_0337\VU-TEST-4", b = @"USB\VID_057E&PID_0337\VU-TEST-5";
            var nodes = new[] { Node(a), Node(b), Node(@"USB\VID_057E&PID_0337\VU-TEST-6", "WINUSB") };
            var from = new[] { "", "HidUsb" };
            string[] Taken(string asked) => VendorUsbDriverInstaller.InboxNodes(Pad, asked, nodes, from).ConvertAll(n => n.InstanceId).ToArray();
            try
            {
                Assert.Equal(new[] { a, b }, Taken(b));
                Ds3DriverInstaller.NoteInboxBind(new[] { a }, landed: false);
                Assert.Equal(new[] { b }, Taken(b));
                Assert.Equal(new[] { a, b }, Taken(a));
            }
            finally { Ds3DriverInstaller.NoteInboxBind(new[] { a }, landed: true); }
        }

        /// <summary>Windows brings the interface up a moment after the bind.
        /// A controller that lands on a later look is neither put back nor
        /// held, and the look goes on for 5 seconds.</summary>
        [Fact]
        public void AnInboxBind_IsWaitedFor()
        {
            const string a = @"USB\VID_057E&PID_0337\VU-TEST-3";
            var putBack = new List<string>();
            int looks = 0, waited = 0;
            try
            {
                Assert.Null(VendorUsbDriverInstaller.BindInbox(a, new[] { a }, _ => true, () => ++looks == 20, putBack.Add, ms => waited += ms));
                Assert.Empty(putBack);
                Assert.False(Ds3DriverInstaller.InboxBindHeld(a));
                Assert.Equal(19 * 250, waited);
            }
            finally { Ds3DriverInstaller.NoteInboxBind(new[] { a }, landed: true); }
        }

        /// <summary>The engine's stop and a canceled pairing do not reach a
        /// bind to Windows' own WinUSB that has begun: cut short, it counted
        /// as failed, and the controller was held until PadForge
        /// restarted.</summary>
        [Theory]
        [InlineData(typeof(VendorUsbDriverInstaller), "BindInboxNow")]
        [InlineData(typeof(Ds3DriverInstaller), "BindInboxWinUsb")]
        public void AnInboxBindThatHasBegun_IsNotCutShort(System.Type type, string method)
        {
            var bind = type.GetMethod(method, System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic);
            Assert.NotNull(bind);
            Assert.DoesNotContain(bind.GetParameters(), p => p.ParameterType == typeof(System.Threading.CancellationToken));
        }

        /// <summary>The take-back undoes only PadForge's own inbox bind:
        /// winusb.inf with the vendor GUID. Not PadForge's package (it goes
        /// with the package), not another program's binding to winusb.inf,
        /// and not a DualShock 3's, which the driver removal takes.</summary>
        [Fact]
        public void TheTakeBack_UndoesOnlyPadForgesInboxBinding()
        {
            var ours = new[] { "{FD826C66-3556-4845-9436-0FE7580DED02}" };
            var ds3 = new[] { "{B35924D6-3E16-4A9E-9782-5524A4B79BAC}" };
            Assert.Equal(ours[0], VendorUsbDriverInstaller.InterfaceGuidValue);
            Assert.True(VendorUsbDriverInstaller.IsInboxBinding("WINUSB", @"C:\WINDOWS\INF\winusb.inf", ours));
            Assert.True(VendorUsbDriverInstaller.IsInboxBinding("WinUSB", "winusb.inf", ours));
            Assert.False(VendorUsbDriverInstaller.IsInboxBinding("WINUSB", "oem98.inf", ours));
            Assert.False(VendorUsbDriverInstaller.IsInboxBinding("WINUSB", "winusb.inf", new[] { "{F72FE0D4-CBCB-407d-8814-9ED673D0DD6B}" }));
            Assert.False(VendorUsbDriverInstaller.IsInboxBinding("WINUSB", "winusb.inf", ds3));
            Assert.False(VendorUsbDriverInstaller.IsInboxBinding("HidUsb", "input.inf", ours));
            Assert.False(VendorUsbDriverInstaller.IsInboxBinding("WINUSB", "winusb.inf", null));
            Assert.False(Ds3DriverInstaller.IsPadForgeInboxBinding("WINUSB", "winusb.inf", ours));
        }
    }
}
