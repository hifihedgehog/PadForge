using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Nefarius.Utilities.DeviceManagement.PnP;

namespace PadForge.Services
{
    /// <summary>
    /// Binds the inbox WinUSB driver to the controllers the SDL fork reads
    /// through libusb (hifihedgehog/SDL#33, the fork's
    /// docs/README-vendor-usb.md). Windows gives these devices no driver, or
    /// its generic HID driver, which reads nothing from them, so each one sits
    /// dead until WinUSB serves it. SDL then opens it at its next device
    /// change.
    ///
    /// <para>The DualShock 3 binding in <see cref="Ds3DriverInstaller"/> is
    /// the template: a package signed on this PC with this PC's certificate,
    /// stocked with DiInstallDriver, forced onto the device with
    /// UpdateDriverForPlugAndPlayDevices, taken only from the no-driver or
    /// HidUsb state and never from another vendor's driver. The package is
    /// what differs. The DS3 package is one fixed INF, and a fixed INF that
    /// names a whole-device ID also matches that device's composite parent
    /// when Windows lists the device as composite, which no source records for
    /// several of these. So each package names the one ID of the node it
    /// binds, as libwdi (Zadig) writes one INF per device: the VID and PID,
    /// plus MI for an interface of a composite device (libwdi.c:1051-1093,
    /// :1420-1425). A composite parent is never a target (libwdi.c:970-978),
    /// since usbccgp is not a state this binds from.</para>
    ///
    /// <para>Only devices whose binding takes nothing that PadForge does not
    /// give back are here. The Intel base station's interface 0 is also its
    /// keyboard, the Prodikeys' interface 1 carries its media and sleep keys,
    /// and the Xbox 360 pads leave XInput by the owner's opt-in decision in
    /// #33 Part 15, so none of those is bound on sight.</para>
    /// </summary>
    internal static class VendorUsbDriverInstaller
    {
        /// <summary>The device interface GUID every package here writes. It
        /// marks a node as bound by PadForge, and libusb reads it to open an
        /// interface of a composite device.</summary>
        internal static readonly Guid InterfaceGuid = new Guid("FD826C66-3556-4845-9436-0FE7580DED02");

        internal const string InfName = "padforge_vendorusb.inf";
        internal const string CatalogName = "padforge_vendorusb.cat";

        /// <summary>Test seam: set by the test assembly for the life of its
        /// process. <see cref="Bind"/> and <see cref="Restore"/> then
        /// change nothing on the PC: no package is written, signed, stocked
        /// or removed and no node's driver is forced, whatever the code
        /// that called them decided. A test works out what would be bound
        /// from scripted nodes, and that keeps it off the drivers while the
        /// code is right. This is for the build in which the code is wrong:
        /// a driver bound from a test stays bound on the PC that ran it,
        /// and a mouse on WinUSB is no pointer. False in production.</summary>
        internal static bool NoDriverChangesForTest;

        internal const string XusbInfName = "padforge_xusb22.inf";
        internal const string XusbCatalogName = "padforge_xusb22.cat";

        /// <summary>The device interface xusb22 registers on each pad or
        /// receiver it serves, the one XInput walks (OpenXInput's
        /// XUSB_INTERFACE_CLASS_GUID, OpenXinput.cpp:697 and :1352 at 359dfbc).</summary>
        internal static readonly Guid XusbInterfaceGuid = new Guid("EC87F1E3-C13B-4100-B5F7-8B84D54260CB");

        /// <summary>The driver a package binds.</summary>
        internal enum BindDriver { WinUsb, Xusb22 }

        /// <summary>Clone Xbox 360 wireless receivers and the Guitar Hero Live
        /// Xbox 360 dongle, which Windows' own Xbox 360 driver serves once an
        /// INF names them (#33's PadForge list). xusb22.inf names only
        /// Microsoft's receiver, pad and Play and Charge cable, so each of
        /// these sits with no driver. xpad lists 045E:0291 and 045E:02A9 as
        /// Xbox 360 wireless receivers (xpad.c:184-185), s-config's receiver
        /// guide finds 05C6:9244 on the same Chinese receiver under Windows 10,
        /// and SDL lists 1430:070B as an Xbox 360 controller
        /// (controller_list.h:275). Users bound each one by picking the Xbox
        /// 360 driver by hand, which Windows 10 version 2004 stopped allowing
        /// for an ID the INF does not name, and then by adding the ID to a copy
        /// of the INF, which is what this package does without the copy.</summary>
        internal static readonly (ushort Vid, ushort Pid, string Name)[] Xusb22Targets =
        {
            (0x045E, 0x0291, "Xbox 360 Wireless Receiver for Windows"),
            (0x045E, 0x02A9, "Xbox 360 Wireless Receiver for Windows"),
            (0x05C6, 0x9244, "Xbox 360 Wireless Receiver for Windows"),
            (0x1430, 0x070B, "Guitar Hero Live Xbox 360 dongle"),
        };

        /// <summary>The compatible ID Windows builds from an original Xbox XID
        /// interface, class 0x58, subclass 0x42 (the fork's
        /// docs/README-xid.md).</summary>
        internal const string XidCompatibleId = @"USB\Class_58&SubClass_42";

        internal enum Match
        {
            /// <summary>The device node, which has no MI.</summary>
            Device,
            /// <summary>The child for one interface number.</summary>
            Interface,
            /// <summary>Every interface child.</summary>
            AnyInterface,
            /// <summary>An interface child whose compatible IDs name a class,
            /// subclass and protocol.</summary>
            InterfaceClass,
        }

        internal readonly record struct Target(
            ushort Vid, ushort Pid, string Name, Match Match, int Interface = -1, string CompatibleId = null);

        /// <summary>The fork's vendor-USB table, each row as its "Bind WinUSB
        /// to" column states it, less the three devices named above.</summary>
        internal static readonly Target[] Targets =
        {
            new(0x057E, 0x0337, "Wii U GameCube adapter", Match.Device),
            new(0x045E, 0x02A0, "Xbox 360 Big Button receiver", Match.Device),
            new(0x045E, 0x02A0, "Xbox 360 Big Button receiver", Match.InterfaceClass,
                CompatibleId: @"USB\Class_FF&SubClass_5D&Prot_04"),
            new(0x14B7, 0x0982, "Gametrak", Match.Device),
            new(0x2CA3, 0x1023, "DJI RC", Match.Interface, 1),
            // I-Force wheels and joysticks, the whole device (README-iforce.md).
            new(0x044F, 0xA01C, "Thrustmaster Motor Sport GT", Match.Device),
            new(0x046D, 0xC281, "Logitech WingMan Force", Match.Device),
            new(0x046D, 0xC291, "Logitech WingMan Formula Force", Match.Device),
            new(0x05EF, 0x020A, "AVB Top Shot Pegasus", Match.Device),
            new(0x05EF, 0x8884, "AVB Mag Turbo Force", Match.Device),
            new(0x05EF, 0x8888, "AVB Top Shot Force Feedback Racing Wheel", Match.Device),
            new(0x061C, 0xC084, "ACT LABS Force RS", Match.Device),
            new(0x061C, 0xC094, "ACT LABS Force RS", Match.Device),
            new(0x061C, 0xC0A4, "ACT LABS Force RS", Match.Device),
            new(0x06A3, 0xFF04, "Saitek R440 Force Wheel", Match.Device),
            new(0x06F8, 0x0001, "Guillemot Race Leader Force Feedback", Match.Device),
            new(0x06F8, 0x0003, "Guillemot Jet Leader Force Feedback", Match.Device),
            new(0x06F8, 0x0004, "Guillemot Force Feedback Racing Wheel", Match.Device),
            new(0x06F8, 0xA302, "Guillemot Jet Leader 3D", Match.Device),
            // Never 0B9A:0800, the GunCon 3: SDL does not read it, and a
            // binding would take it from the tools that do (#33 Part 9).
            new(0x0B9A, 0x016A, "Namco GunCon 2", Match.Device),
            // Train controllers, one interface each (README-train.md).
            new(0x0AE4, 0x0004, "Densha de GO! controller", Match.Device),
            new(0x0AE4, 0x0005, "Densha de GO! Shinkansen controller", Match.Device),
            new(0x0AE4, 0x0007, "Densha de GO! Ryojohen controller", Match.Device),
            new(0x0AE4, 0x0101, "Multi Train Controller", Match.Device),
            new(0x1C06, 0x77A7, "Train Mascon", Match.Device),
            new(0x0B9A, 0x0910, "Namco USIO", Match.Device),
            new(0x0B9A, 0x0900, "Namco USIO", Match.Device),
            new(0x1CCF, 0x8008, "Konami P3IO", Match.Device),
            new(0x1CCF, 0x8008, "Konami P3IO", Match.AnyInterface),
            new(0x1CCF, 0x8010, "Konami P4IO", Match.Device),
            new(0x1CCF, 0x8010, "Konami P4IO", Match.Interface, 0),
            new(0x068E, 0x00F0, "CH Products Multi-Function Panel", Match.Device),
            // Interface 1 only. Interface 0, the keyboard, stays with Windows.
            new(0x1603, 0x0002, "Ergodex DX1", Match.Interface, 1),
            new(0x131D, 0x0150, "NaturalPoint TrackIR 2", Match.Device),
            new(0x131D, 0x0155, "NaturalPoint TrackIR 3", Match.Device),
            new(0x3561, 0x1904, "Tacx T1904", Match.Device),
            new(0x3561, 0x1932, "Tacx T1932", Match.Device),
        };

        /// <summary>The IDs of the fork's XID table
        /// (src/joystick/hidapi/SDL_hidapi_xid_proto.c, xid_known_devices) and
        /// the Steel Battalion's. README-xid.md binds by these only when
        /// Windows lists no class 0x58 compatible ID for a device.</summary>
        internal static readonly (ushort Vid, ushort Pid)[] XidIdentities =
        {
            (0x044F, 0x0F00), (0x044F, 0x0F03), (0x044F, 0x0F07), (0x044F, 0x0F10),
            (0x045E, 0x0202), (0x045E, 0x0285), (0x045E, 0x0287), (0x045E, 0x0288), (0x045E, 0x0289),
            (0x046D, 0xCA84), (0x046D, 0xCA88), (0x046D, 0xCA8A),
            (0x05FD, 0x1007), (0x05FD, 0x107A), (0x05FE, 0x3030), (0x05FE, 0x3031),
            (0x062A, 0x0020), (0x062A, 0x0033), (0x06A3, 0x0200), (0x06A3, 0x0201),
            (0x0738, 0x4506), (0x0738, 0x4516), (0x0738, 0x4520), (0x0738, 0x4522), (0x0738, 0x4526),
            (0x0738, 0x4530), (0x0738, 0x4536), (0x0738, 0x4540), (0x0738, 0x4556), (0x0738, 0x4586),
            (0x0738, 0x4588), (0x0738, 0x45FF), (0x0738, 0x4743), (0x0738, 0x6040),
            (0x0B9A, 0x016B), (0x0C12, 0x0005), (0x0C12, 0x8801), (0x0C12, 0x8802), (0x0C12, 0x8809),
            (0x0C12, 0x880A), (0x0C12, 0x8810), (0x0C12, 0x9902), (0x0D2F, 0x0002),
            (0x0E4C, 0x1097), (0x0E4C, 0x1103), (0x0E4C, 0x2390), (0x0E4C, 0x3240), (0x0E4C, 0x3510),
            (0x0E6F, 0x0003), (0x0E6F, 0x0005), (0x0E6F, 0x0006), (0x0E6F, 0x0008),
            (0x0E8F, 0x0201), (0x0E8F, 0x3008), (0x0F30, 0x010B), (0x0F30, 0x0202), (0x0F30, 0x8888),
            (0x102C, 0xFF0C), (0x1292, 0x3006), (0x12AB, 0x8809), (0x1430, 0x8888),
            (0x3767, 0x0101), (0xFFFF, 0xFFFF),
            (0x0A7B, 0xD000), // Steel Battalion
        };

        /// <summary>One present node of the USB enumerator. Interface is the
        /// MI number, or -1 for a device node.</summary>
        internal readonly record struct UsbNode(
            string InstanceId, ushort Vid, ushort Pid, int Interface, string Service,
            string[] HardwareIds, string[] CompatibleIds);

        /// <summary>What to bind: the hardware or compatible ID the package
        /// names and UpdateDriverForPlugAndPlayDevices matches.</summary>
        internal readonly record struct BindPlan(string BindId, string Name, BindDriver Driver = BindDriver.WinUsb);

        /// <summary>The binding a node needs, or null. A node qualifies only
        /// with no driver or on HidUsb, the allowlist of
        /// <see cref="Ds3DriverInstaller.IsUsbPadNeedingWinUsb"/>. usbccgp, a
        /// vendor driver, and WinUSB itself are left alone.</summary>
        internal static BindPlan? Plan(in UsbNode node)
        {
            string service = node.Service ?? string.Empty;
            bool noDriver = service.Length == 0;

            // Windows' own Xbox 360 driver for the devices only an INF keeps
            // from it. The device node, as xusb22.inf binds Microsoft's
            // receiver, and from no driver alone.
            if (noDriver && node.Interface < 0)
            {
                foreach (var x in Xusb22Targets)
                    if (x.Vid == node.Vid && x.Pid == node.Pid)
                        return new BindPlan(BindId(node), x.Name, BindDriver.Xusb22);
            }

            // Windows has no driver for an XID interface, whatever its IDs, so
            // a class 0x58 node is bound from the no-driver state alone. The
            // package names the compatible ID, which also lets Windows bind
            // any later XID device to it on its own.
            if (HasCompatibleId(node, XidCompatibleId))
                return noDriver ? new BindPlan(XidCompatibleId, "Original Xbox controller") : null;

            if (!noDriver && !service.Equals("HidUsb", StringComparison.OrdinalIgnoreCase))
                return null;

            foreach (var t in Targets)
            {
                if (t.Vid == node.Vid && t.Pid == node.Pid && Matches(t, node))
                    return new BindPlan(BindId(node), t.Name);
            }

            if (noDriver && node.Interface < 0 && Array.IndexOf(XidIdentities, (node.Vid, node.Pid)) >= 0)
                return new BindPlan(BindId(node), "Original Xbox controller");
            return null;
        }

        private static bool Matches(in Target t, in UsbNode node) => NodeMatches(t.Match, t.Interface, t.CompatibleId, node);

        private static bool NodeMatches(Match match, int iface, string compatibleId, in UsbNode node) => match switch
        {
            Match.Device => node.Interface < 0,
            Match.Interface => node.Interface == iface,
            Match.AnyInterface => node.Interface >= 0,
            Match.InterfaceClass => node.Interface >= 0 && HasCompatibleId(node, compatibleId),
            _ => false,
        };

        // ── Opt-in bindings ──────────────────────────────────────────────
        //
        // WinUSB takes something from these that PadForge does not give back,
        // so each is bound only when the user asks, from its row on the
        // Devices page, and one click gives Windows its driver back. Rules 1
        // to 5 of #33 Part 15's Decision: opt-in with the cost stated, the
        // binding persistent on the device node, owned through PadForge's
        // interface GUID, checked at every start, and reversed through
        // DiUninstallDriver.

        /// <summary>The opt-in bindings. Every kind has an arm of its own in
        /// <see cref="NameOf"/>, in the Devices page's button text
        /// (DevicesViewModel.DriverBindText) and in the cost the confirm
        /// dialog states (MainWindow.DriverCost). TouchSenseMouse is a
        /// mouse with a TouchSense buzz motor (#494): bound to WinUSB it
        /// can be rumbled, and Windows stops using it as a pointer. It is
        /// the one kind whose node is also asked for a descriptor shape
        /// before it is offered (<see cref="QueryOptIn"/>). Keyboard is any
        /// USB keyboard the user takes from Windows for PadForge alone
        /// (#549): it is offered by its row's HID collection, not by its
        /// IDs, so it has no row in <see cref="OptIns"/>
        /// (<see cref="WinUsbKeyboardBinding.QueryOffer"/>). Mouse is any USB
        /// mouse taken the same way, offered by its mouse collection. Append
        /// only: a kind's place is never reused.</summary>
        internal enum OptInKind { Xbox360Pad, Xbox360Receiver, IntelBaseStation, Prodikeys, TouchSenseMouse, Keyboard, Mouse }

        /// <summary>One opt-in device. Revision names the bcdDevice a whole
        /// device must carry, and From the drivers it is bound from.</summary>
        internal readonly record struct OptInTarget(
            ushort Vid, ushort Pid, Match Match, int Interface, string Revision, OptInKind Kind, string[] From);

        internal static readonly OptInTarget[] OptIns =
        {
            // The wired pads whose chatpad the fork reads, bcdDevice 1.10 and
            // 1.14 (#33 Part 15, xboxdrv's check), and the wireless receiver,
            // each from xusb22.
            new(0x045E, 0x028E, Match.Device, -1, "0110", OptInKind.Xbox360Pad, new[] { "xusb22" }),
            new(0x045E, 0x028E, Match.Device, -1, "0114", OptInKind.Xbox360Pad, new[] { "xusb22" }),
            new(0x045E, 0x0719, Match.Device, -1, "0100", OptInKind.Xbox360Receiver, new[] { "xusb22" }),
            // The Intel base station's interface 0 is also its keyboard (#33
            // Part 1), whether Windows lists the station as composite or not.
            new(0x8086, 0xC013, Match.Interface, 0, null, OptInKind.IntelBaseStation, new[] { "", "HidUsb" }),
            new(0x8086, 0xC013, Match.Device, -1, null, OptInKind.IntelBaseStation, new[] { "", "HidUsb" }),
            // The Prodikeys' interface 1 carries its media and sleep keys (#33 Part 7).
            new(0x041E, 0x2801, Match.Interface, 1, null, OptInKind.Prodikeys, new[] { "", "HidUsb" }),
            // TouchSense mice (#494), the three IDs of TouchSenseProtocol.Mice.
            // Each is one interface, so the node to bind is the device's
            // own (the iFeel Mouse's configuration descriptor, tactile-cvs
            // tactile/support/logs/ifeel.log,v:85-89), and Windows' own INF
            // names each ID (C:/Windows/INF/input.inf:301-303), so the
            // restore puts its HID driver back. From HidUsb alone: the
            // shape a node must show is read from its mouse collection,
            // which a node with no driver does not have. The iFeel Mouse
            // and the iFeel MouseMan first, which the vendor's driver
            // serves with one device class, then the second iFeel Mouse
            // ID, which gets the same frame on channel 0 from another.
            new(0x046D, 0xC030, Match.Device, -1, null, OptInKind.TouchSenseMouse, new[] { "HidUsb" }),
            new(0x046D, 0xC032, Match.Device, -1, null, OptInKind.TouchSenseMouse, new[] { "HidUsb" }),
            new(0x046D, 0xC031, Match.Device, -1, null, OptInKind.TouchSenseMouse, new[] { "HidUsb" }),
        };

        /// <summary>What the Devices page offers for a device: to bind it,
        /// to restore Windows' driver, or nothing (null).</summary>
        internal sealed record OptInOffer(OptInKind Kind, BindPlan? Bind, string[] From, string NodeId, bool Restore);

        /// <summary>The device name an opt-in package gives Device Manager.
        /// A kind with no arm here is refused, so one appended later never
        /// takes another kind's name.</summary>
        internal static string NameOf(OptInKind kind) => kind switch
        {
            OptInKind.Xbox360Pad => "Xbox 360 Controller",
            OptInKind.Xbox360Receiver => "Xbox 360 Wireless Receiver",
            OptInKind.IntelBaseStation => "Intel Wireless Series base station",
            OptInKind.Prodikeys => "Creative Prodikeys PC-MIDI",
            OptInKind.TouchSenseMouse => "TouchSense mouse",
            OptInKind.Keyboard => "Keyboard read by PadForge",
            OptInKind.Mouse => "Mouse read by PadForge",
            _ => throw new ArgumentOutOfRangeException(nameof(kind)),
        };

        /// <summary>Whether a Devices-page row with these IDs is the target's
        /// device. A pad on the wireless receiver reports the wireless
        /// controller's 045E:02A1 through XInput, not the receiver's
        /// 0719.</summary>
        private static bool RowIsTarget(in OptInTarget t, ushort vid, ushort pid)
            => t.Vid == vid && (t.Pid == pid || (t.Kind == OptInKind.Xbox360Receiver && pid == 0x02A1));

        /// <summary>The offer for a device row with these IDs, from the
        /// present USB nodes: a bind when a node sits on a driver the target
        /// is bound from, a restore when a node is on WinUSB with PadForge's
        /// interface active. A node on anything else is not PadForge's to
        /// touch. A TouchSense mouse is offered the bind only when its own
        /// mouse collection declares the buzz report
        /// (<paramref name="declaresBuzz"/>, by default
        /// <see cref="TouchSenseBinding.NodeDeclaresBuzz"/>): only the iFeel
        /// Mouse's descriptor is on record, so its siblings' IDs alone do
        /// not say that they take the frames. No other kind is asked
        /// anything beyond its IDs, its interface and its revision.</summary>
        internal static OptInOffer QueryOptIn(ushort vid, ushort pid, IReadOnlyList<UsbNode> nodes,
            Func<string, bool> ours = null, Func<UsbNode, bool> declaresBuzz = null)
        {
            ours ??= HasActiveInterface;
            declaresBuzz ??= TouchSenseBinding.NodeDeclaresBuzz;
            foreach (var t in OptIns)
            {
                if (!RowIsTarget(t, vid, pid)) continue;
                foreach (var n in nodes)
                {
                    if (n.Vid != t.Vid || n.Pid != t.Pid || !NodeMatches(t.Match, t.Interface, null, n)) continue;
                    string revisionId = t.Revision == null ? null : $@"USB\VID_{t.Vid:X4}&PID_{t.Pid:X4}&REV_{t.Revision}";
                    if (revisionId != null && !Names(n, revisionId)) continue;

                    string service = n.Service ?? string.Empty;
                    if (t.From.Any(f => f.Equals(service, StringComparison.OrdinalIgnoreCase)))
                    {
                        // A mouse that does not declare the report is
                        // offered nothing, and another node of the same
                        // model may still declare it.
                        if (t.Kind == OptInKind.TouchSenseMouse && !declaresBuzz(n)) continue;
                        return new OptInOffer(t.Kind, new BindPlan(revisionId ?? BindId(n), NameOf(t.Kind)), t.From, n.InstanceId, false);
                    }
                    if (service.Equals("WINUSB", StringComparison.OrdinalIgnoreCase) && ours(n.InstanceId))
                        return new OptInOffer(t.Kind, null, t.From, n.InstanceId, true);
                }
            }
            return null;
        }

        /// <summary>Whether a Devices-page row can carry an opt-in offer at
        /// all, checked before any USB node is read.</summary>
        internal static bool IsOptInRow(ushort vid, ushort pid)
            => OptIns.Any(t => RowIsTarget(t, vid, pid));

        /// <summary>Whether a table of this class names a node, so it reached
        /// the package as a vendor pad, an opt-in or a G19's screen and keeps
        /// that path: <see cref="Targets"/>, <see cref="OptIns"/>,
        /// <see cref="Xusb22Targets"/>, <see cref="XidIdentities"/> and the
        /// screen interface <see cref="PadForge.Common.Input.KeyboardScreens.G19UsbScreen"/>
        /// binds. Each row is held to its own interface, so a device's other
        /// interface, a keyboard beside a pad's for one, is no such
        /// node.</summary>
        internal static bool IsClaimedByATable(in UsbNode node)
        {
            foreach (var t in Targets)
                if (t.Vid == node.Vid && t.Pid == node.Pid && Matches(t, node)) return true;
            foreach (var t in OptIns)
                if (t.Vid == node.Vid && t.Pid == node.Pid && NodeMatches(t.Match, t.Interface, null, node)) return true;
            foreach (var x in Xusb22Targets)
                if (x.Vid == node.Vid && x.Pid == node.Pid && node.Interface < 0) return true;
            if (node.Interface < 0 && Array.IndexOf(XidIdentities, (node.Vid, node.Pid)) >= 0) return true;
            if (HasCompatibleId(node, XidCompatibleId)) return true;
            return node.Vid == PadForge.Common.Input.KeyboardScreens.G19UsbScreen.Vid
                && node.Pid == PadForge.Common.Input.KeyboardScreens.G19UsbScreen.Pid && node.Interface == 0;
        }

        /// <summary>The kind an opted-in ID belongs to, or null.</summary>
        internal static OptInKind? KindOfId(string id)
        {
            if (string.IsNullOrEmpty(id)) return null;
            foreach (var t in OptIns)
                if (id.StartsWith($@"USB\VID_{t.Vid:X4}&PID_{t.Pid:X4}", StringComparison.OrdinalIgnoreCase))
                    return t.Kind;
            return null;
        }

        /// <summary>The opted-in IDs whose devices Windows has put back on
        /// the driver they were taken from, for Part 15's rule 4: PadForge
        /// says so at start. A node on another port is a new node, and
        /// Windows gives it its own driver too.</summary>
        internal static List<string> MovedBack(IEnumerable<string> optedIn, IReadOnlyList<UsbNode> nodes)
        {
            var moved = new List<string>();
            if (optedIn == null) return moved;
            foreach (string id in optedIn.Where(i => !string.IsNullOrWhiteSpace(i)).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                var target = OptIns.FirstOrDefault(t => id.StartsWith($@"USB\VID_{t.Vid:X4}&PID_{t.Pid:X4}", StringComparison.OrdinalIgnoreCase));
                if (target.From == null) continue;
                if (nodes.Any(n => Names(n, id)
                        && target.From.Any(f => f.Equals(n.Service ?? string.Empty, StringComparison.OrdinalIgnoreCase))))
                    moved.Add(id);
            }
            return moved;
        }

        /// <summary>Gives the node back to Windows: DiUninstallDriver on the
        /// package bound to it installs the best remaining driver on every
        /// device that package serves, xusb22 or HidUsb here, and the package
        /// leaves the driver store (Nefarius Devcon.DeleteDriver). Only a
        /// package PadForge wrote is removed. A node that is not present is
        /// read through its stored properties: with its package gone it takes
        /// Windows' driver when it returns, and there is nothing to wait for
        /// now. A node PadForge bound to Windows' own WinUSB
        /// (<see cref="IsInboxBinding"/>) has the value PadForge wrote deleted
        /// and is uninstalled and re-enumerated, so it comes back on its own
        /// driver. Another program's driver stays.</summary>
        internal static bool Restore(string instanceId, Action<string> log, CancellationToken ct)
        {
            // The test host changes no driver (NoDriverChangesForTest).
            if (NoDriverChangesForTest) return false;
            try
            {
                bool present = ServiceOf(instanceId) != null;
                var dev = PnPDevice.GetDeviceByInstanceId(instanceId, present ? DeviceLocationFlags.Normal : DeviceLocationFlags.Phantom);
                string inf = dev.GetProperty<string>(DevicePropertyKey.Device_DriverInfPath);
                string provider = dev.GetProperty<string>(DevicePropertyKey.Device_DriverProvider);
                // PadForge's own binding to Windows' WinUSB, made on a PC that
                // refused its package, is PadForge's to undo too.
                bool inbox = present && IsInboxBinding(ServiceOf(instanceId), inf, InterfaceGuidsOf(instanceId));
                if (!inbox && (string.IsNullOrEmpty(inf) || !string.Equals(provider, "PadForge", StringComparison.Ordinal)))
                {
                    log($"{instanceId}: its driver is {inf ?? "(none)"} from {provider ?? "(unknown)"}, not PadForge's, so it stays.");
                    return false;
                }
                string path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "INF", inf);
                // From here the device leaves and comes back on Windows'
                // driver: the connection overlays wait for it to settle (#600
                // item 42). A take-back refused above changed nothing.
                PadForge.Engine.OwnDrops.Settle();
                // Removing the package has Windows restart the node on its
                // own driver, so PadForge lets go of the node first, and
                // opens nothing on it until the wait below is over.
                using var letGo = LetGoOf(instanceId);
                if (inbox)
                {
                    // The value PadForge wrote goes, and the node is
                    // uninstalled and re-enumerated onto its own driver.
                    Ds3DriverInstaller.RestoreInboxBinding(instanceId, log);
                }
                else
                {
                    RemovePackage(inf, path);
                    if (!present)
                    {
                        log($"{instanceId} is not plugged in, and {inf} was removed.");
                        return true;
                    }
                }

                string done = inbox ? "PadForge's binding to winusb.inf was undone" : $"{inf} was removed";
                for (int i = 0; i < 20 && !ct.IsCancellationRequested; i++)
                {
                    string service = ServiceOf(instanceId);
                    if (service != null && !service.Equals("WINUSB", StringComparison.OrdinalIgnoreCase))
                    {
                        log($"{instanceId} is back on {(service.Length == 0 ? "no driver" : service)}.");
                        return true;
                    }
                    Thread.Sleep(250);
                }
                log($"{instanceId}: {done}, and the node still reports {ServiceOf(instanceId) ?? "(unknown)"}.");
                return false;
            }
            catch (Exception ex)
            {
                log($"{instanceId}: restoring the Windows driver failed: {ex.Message}");
                return false;
            }
        }

        /// <summary>The node's DeviceInterfaceGUIDs, from Device Parameters,
        /// or null.</summary>
        private static string[] InterfaceGuidsOf(string instanceId)
        {
            try
            {
                using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(
                    @"SYSTEM\CurrentControlSet\Enum\" + instanceId + @"\Device Parameters");
                return key?.GetValue("DeviceInterfaceGUIDs") as string[];
            }
            catch { return null; }
        }

        internal static bool HasCompatibleId(in UsbNode node, string id)
            => node.CompatibleIds != null
               && node.CompatibleIds.Any(c => c.Equals(id, StringComparison.OrdinalIgnoreCase));

        /// <summary>The node's own ID without REV, as libwdi forms it.</summary>
        internal static string BindId(in UsbNode node) => node.Interface < 0
            ? $@"USB\VID_{node.Vid:X4}&PID_{node.Pid:X4}"
            : $@"USB\VID_{node.Vid:X4}&PID_{node.Pid:X4}&MI_{node.Interface:X2}";

        /// <summary>Reads VID, PID and MI from a USB instance ID such as
        /// <c>USB\VID_8086&amp;PID_C013&amp;MI_00\7&amp;1A2B3C&amp;0&amp;0000</c>.
        /// Only the device part, before the second backslash, is read. A node
        /// without a VID and PID there, a root hub for one, is no target, and
        /// neither is a device part with any other token, such as the
        /// <c>&amp;LAMPARRAY</c> children a Logitech receiver lists: the table
        /// describes devices and their interfaces, nothing else.</summary>
        internal static bool TryParseUsbInstanceId(string instanceId, out ushort vid, out ushort pid, out int mi)
        {
            vid = 0;
            pid = 0;
            mi = -1;
            if (string.IsNullOrEmpty(instanceId)
                || !instanceId.StartsWith(@"USB\", StringComparison.OrdinalIgnoreCase))
                return false;
            string device = instanceId.Substring(4);
            int end = device.IndexOf('\\');
            if (end >= 0) device = device.Substring(0, end);

            bool haveVid = false, havePid = false;
            foreach (string token in device.Split('&'))
            {
                if (token.StartsWith("VID_", StringComparison.OrdinalIgnoreCase))
                    haveVid = ushort.TryParse(token.AsSpan(4), System.Globalization.NumberStyles.HexNumber, null, out vid);
                else if (token.StartsWith("PID_", StringComparison.OrdinalIgnoreCase))
                    havePid = ushort.TryParse(token.AsSpan(4), System.Globalization.NumberStyles.HexNumber, null, out pid);
                else if (token.StartsWith("MI_", StringComparison.OrdinalIgnoreCase)
                         && byte.TryParse(token.AsSpan(3), System.Globalization.NumberStyles.HexNumber, null, out byte n))
                    mi = n;
                else
                    return false;
            }
            return haveVid && havePid;
        }

        /// <summary>The package's INF: WinUSB for the one ID, on x64 and
        /// ARM64, with PadForge's interface GUID. The DS3 package's INF
        /// (Resources/BthPS3/WinUSB/ds3_winusb.inf) with its models replaced,
        /// ASCII with CRLF line ends.</summary>
        internal static string BuildInf(string bindId, string name)
        {
            string device = new string((name + " (WinUSB)")
                .Where(c => c >= 0x20 && c < 0x7F && c != '"' && c != '%').ToArray());
            var lines = new[]
            {
                "; " + InfName,
                "; Binds the inbox WinUSB driver to one controller the SDL fork reads through",
                "; libusb. PadForge wrote this INF and signed its catalog on this PC.",
                "",
                "[Version]",
                "Signature   = \"$Windows NT$\"",
                "Class       = USBDevice",
                "ClassGUID   = {88BAE032-5A81-49F0-BC3D-A4FF138216D6}",
                "Provider    = %ProviderName%",
                "CatalogFile = " + CatalogName,
                "DriverVer   = 09/26/2026,1.0.0.0",
                "PnpLockdown = 1",
                "",
                "[Manufacturer]",
                "%ProviderName% = Standard,NTamd64,NTarm64",
                "",
                "[Standard.NTamd64]",
                "%DeviceName% = USB_Install, " + bindId,
                "",
                "[Standard.NTarm64]",
                "%DeviceName% = USB_Install, " + bindId,
                "",
                "[USB_Install]",
                "Include = winusb.inf",
                "Needs   = WINUSB.NT",
                "",
                "[USB_Install.Services]",
                "Include = winusb.inf",
                "Needs   = WINUSB.NT.Services",
                "",
                "[USB_Install.HW]",
                "AddReg = Dev_AddReg",
                "",
                "[Dev_AddReg]",
                "HKR,,DeviceInterfaceGUIDs,0x10000,\"{" + InterfaceGuid.ToString().ToUpperInvariant() + "}\"",
                "",
                "[Strings]",
                "ProviderName = \"PadForge\"",
                "DeviceName   = \"" + device + "\"",
            };
            return string.Join("\r\n", lines) + "\r\n";
        }

        /// <summary>The package's INF for an xusb22 target: Windows' own Xbox
        /// 360 driver for the one ID, its install and service sections taken
        /// from xusb22.inf by Include and Needs, as the WinUSB package takes
        /// winusb.inf's. xusb22.inf installs every device it names through
        /// CC_Install and CC_Install.Services, and its class is XnaComposite.
        /// The class entry repeats xusb22.inf's for a PC that never installed
        /// it. ASCII with CRLF line ends.</summary>
        internal static string BuildXusbInf(string bindId, string name)
        {
            string device = new string(name
                .Where(c => c >= 0x20 && c < 0x7F && c != '"' && c != '%').ToArray());
            var lines = new[]
            {
                "; " + XusbInfName,
                "; Binds Windows' own Xbox 360 driver, xusb22, to one receiver or controller",
                "; that xusb22.inf does not name. PadForge wrote this INF and signed its",
                "; catalog on this PC.",
                "",
                "[Version]",
                "Signature   = \"$Windows NT$\"",
                "Class       = XnaComposite",
                "ClassGUID   = {D61CA365-5AF4-4486-998B-9DB4734C6CA3}",
                "Provider    = %ProviderName%",
                "CatalogFile = " + XusbCatalogName,
                "DriverVer   = 09/27/2026,1.0.0.0",
                "PnpLockdown = 1",
                "",
                "[ClassInstall32]",
                "AddReg = Class_AddReg",
                "",
                "[Class_AddReg]",
                "HKR,,,,%ClassName%",
                "HKR,,NoInstallClass,,1",
                "HKR,,IconPath,0x10000,\"%%SystemRoot%%\\System32\\setupapi.dll,-40\"",
                "",
                "[Manufacturer]",
                "%ProviderName% = Standard,NTamd64,NTarm64",
                "",
                "[Standard.NTamd64]",
                "%DeviceName% = Xusb_Install, " + bindId,
                "",
                "[Standard.NTarm64]",
                "%DeviceName% = Xusb_Install, " + bindId,
                "",
                "[Xusb_Install]",
                "Include = xusb22.inf",
                "Needs   = CC_Install",
                "",
                "[Xusb_Install.Services]",
                "Include = xusb22.inf",
                "Needs   = CC_Install.Services",
                "",
                "[Strings]",
                "ProviderName = \"PadForge\"",
                "ClassName    = \"Xbox 360 Peripherals\"",
                "DeviceName   = \"" + device + "\"",
            };
            return string.Join("\r\n", lines) + "\r\n";
        }

        /// <summary>Where a package is staged: its own folder under
        /// PadForge\VendorUsb in the temp folder, named for the ID
        /// (#600).</summary>
        internal static string StagingDirectory(string bindId)
        {
            var name = new StringBuilder();
            foreach (char c in bindId) name.Append(char.IsLetterOrDigit(c) ? c : '_');
            return Path.Combine(Path.GetTempPath(), "PadForge", "VendorUsb", name.ToString());
        }

        /// <summary>Binds WinUSB to the nodes the plan's ID names, and says
        /// whether the planned node is on WinUSB with PadForge's interface
        /// active afterward. <paramref name="from"/> names the drivers a node
        /// may be taken from: no driver and HidUsb unless an opt-in says
        /// otherwise. <paramref name="kind"/> is the opt-in's, for the
        /// refusals <see cref="WhyNotBind"/> makes by kind.</summary>
        internal static bool Bind(BindPlan plan, string instanceId, IReadOnlyList<UsbNode> nodes,
            Action<string> log, CancellationToken ct, string[] from = null, OptInKind? kind = null)
        {
            // The test host changes no driver (NoDriverChangesForTest).
            if (NoDriverChangesForTest) return false;
            bool xusb = plan.Driver == BindDriver.Xusb22;
            string service = xusb ? "xusb22" : "WINUSB";
            string driverName = xusb ? "xusb22" : "WinUSB";
            from ??= xusb ? new[] { "" } : new[] { "", "HidUsb" };
            try
            {
                // Nothing is staged for a bind that is not made.
                if (WhyNotBind(plan, instanceId, nodes, from, out string why, kind) != BindRefusal.None)
                {
                    log(why);
                    return false;
                }

                // This PC refused PadForge's package earlier in this run, and
                // nothing about that changes before PadForge restarts.
                var route = RouteFor(plan, kind ?? KindOfId(plan.BindId), Ds3DriverInstaller.PackageRefused);
                if (route == BindRoute.None)
                {
                    log($"{plan.Name}: Windows refused PadForge's driver package on this PC, so {plan.BindId} stays as it is.");
                    return false;
                }

                // From here the device leaves and comes back on another
                // driver: the connection overlays wait for it to settle (#600
                // item 42). A bind refused above changed nothing.
                PadForge.Engine.OwnDrops.Settle();

                if (route == BindRoute.Inbox)
                    return BindInboxNow(plan, instanceId, nodes, from, log);

                // Each driver's package in its own folder, since the catalog
                // step catalogs every INF it finds in one.
                string dir = StagingDirectory(xusb ? plan.BindId + "_xusb22" : plan.BindId);
                Directory.CreateDirectory(dir);
                string catalog = xusb ? XusbCatalogName : CatalogName;
                string inf = Path.Combine(dir, xusb ? XusbInfName : InfName);
                File.WriteAllText(inf, xusb ? BuildXusbInf(plan.BindId, plan.Name) : BuildInf(plan.BindId, plan.Name),
                    Encoding.ASCII);

                // Signed fresh on every bind, as the DS3 package is, so a
                // catalog left from an earlier INF never covers this one.
                if (!SignPackage(dir, catalog, log))
                    return false;
                if (!Ds3DriverInstaller.IsCatalogTrusted(Path.Combine(dir, catalog), out string signer))
                {
                    log($"{plan.Name}: the package is still untrusted (signer: {signer ?? "unknown"}), "
                        + "so Windows would refuse it.");
                    return false;
                }

                // DiInstallDriver stocks the driver store, so a later plug-in
                // with no driver takes the package on its own. The forced
                // update binds the node now: ranking prefers an inbox driver,
                // HidUsb here, over a package signed on this PC, which is why
                // the DS3 bind forces it too.
                if (!StockPackage(inf, out bool reboot))
                    log($"{plan.Name}: DiInstallDriver declined {plan.BindId}.");
                else if (reboot)
                    log($"{plan.Name}: Windows asked for a restart after the install.");
                // The forced update restarts every node the ID names, one
                // that is on the package already included, so PadForge
                // lets go of each of them first, and opens nothing on any
                // of them until the wait below is over.
                var letGo = new List<IDisposable>();
                try
                {
                    foreach (var n in nodes)
                        if (Names(n, plan.BindId)) letGo.Add(LetGoOf(n.InstanceId));
                    if (!ForceDriver(plan.BindId, inf))
                    {
                        int err = Marshal.GetLastWin32Error();
                        log($"{plan.Name}: forced {driverName} bind for {plan.BindId} returned err={err}.");
                        // The signature refusal: no package was installed,
                        // and none signed with this certificate will be.
                        if (Ds3DriverInstaller.NotePackageInstallError(err))
                        {
                            log($"{plan.Name}: Windows refused PadForge's driver package on this PC. "
                                + "No package is offered again until PadForge restarts.");
                            return RouteFor(plan, kind ?? KindOfId(plan.BindId), true) == BindRoute.Inbox
                                && BindInboxNow(plan, instanceId, nodes, from, log);
                        }
                    }

                    // Done means the node itself is on the driver and the
                    // driver's interface on it is active, not that a call
                    // returned true: PadForge's for WinUSB, the XUSB one
                    // XInput walks for xusb22.
                    var active = xusb ? XusbInterfaceGuid : InterfaceGuid;
                    for (int i = 0; i < 20 && !ct.IsCancellationRequested; i++)
                    {
                        if (string.Equals(ServiceOf(instanceId), service, StringComparison.OrdinalIgnoreCase)
                            && HasActiveInterface(instanceId, active))
                        {
                            log($"{plan.Name} ({instanceId}) is on {driverName}.");
                            return true;
                        }
                        Thread.Sleep(250);
                    }
                    log($"{plan.Name}: {instanceId} is still on {ServiceOf(instanceId) ?? "(unknown)"} after the bind.");
                    return false;
                }
                finally
                {
                    foreach (var hold in letGo) hold.Dispose();
                }
            }
            catch (Exception ex)
            {
                log($"{plan.Name}: {driverName} bind failed: {ex.Message}");
                return false;
            }
        }

        /// <summary>Binds the nodes the plan's ID names to Windows' own
        /// WinUSB (<see cref="Ds3DriverInstaller.BindNodeToInboxWinUsb"/>),
        /// each with the GUID PadForge's package writes, so libusb finds an
        /// interface of a composite device through the same
        /// DeviceInterfaceGUIDs value (windows_winusb.c get_guid) and the
        /// bind's own proof, the interface active on the node, holds as on
        /// the package route. <see cref="InboxNodes"/> says which nodes. A
        /// bind that has begun is waited out, for the 5 seconds of
        /// <see cref="BindInbox"/> at most, even when the engine stops
        /// meanwhile: nobody knows yet whether it worked, and a node left on
        /// WinUSB with no interface is never offered a bind again.</summary>
        private static bool BindInboxNow(BindPlan plan, string instanceId, IReadOnlyList<UsbNode> nodes,
            string[] from, Action<string> log)
        {
            if (NoDriverChangesForTest) return false;
            var named = InboxNodes(plan, instanceId, nodes, from);
            if (!named.Any(n => string.Equals(n.InstanceId, instanceId, StringComparison.OrdinalIgnoreCase)))
            {
                log($"{plan.Name}: {instanceId} is not on a driver the bind takes it from, so it stays as it is.");
                return false;
            }
            var letGo = named.Select(n => LetGoOf(n.InstanceId)).ToList();
            try
            {
                var service = named.ToDictionary(n => n.InstanceId, n => n.Service ?? string.Empty, StringComparer.OrdinalIgnoreCase);
                string failed = BindInbox(instanceId, named.Select(n => n.InstanceId).ToList(),
                    id => Ds3DriverInstaller.BindNodeToInboxWinUsb(id, service[id], InterfaceGuidValue, log),
                    () => string.Equals(ServiceOf(instanceId), "WINUSB", StringComparison.OrdinalIgnoreCase)
                        && HasActiveInterface(instanceId, InterfaceGuid),
                    id =>
                    {
                        // A node left on WinUSB goes back to its own driver.
                        // One whose bind failed was put back already.
                        if (!string.Equals(ServiceOf(id), "WINUSB", StringComparison.OrdinalIgnoreCase)) return;
                        try { Ds3DriverInstaller.RestoreInboxBinding(id, log); }
                        catch (Exception ex) { log($"Could not return {id} to its own driver: {ex.Message}"); }
                    },
                    Thread.Sleep);
                log(failed == null
                    ? $"{plan.Name} ({instanceId}) is on Windows' own WinUSB driver."
                    : $"{plan.Name}: Windows' own WinUSB driver did not take {failed}, so it is back on its own driver"
                      + " and the automatic bind leaves it until PadForge restarts.");
                return failed == null;
            }
            finally
            {
                foreach (var hold in letGo) hold.Dispose();
            }
        }

        /// <summary>The nodes a bind to Windows' own WinUSB takes: those the
        /// forced update would, on a driver the bind takes nodes from. A node
        /// whose inbox bind failed this run is left out unless it is
        /// <paramref name="instanceId"/>, the one asked for: it is another
        /// controller of the model, and a try drops it for nothing.</summary>
        internal static List<UsbNode> InboxNodes(BindPlan plan, string instanceId, IReadOnlyList<UsbNode> nodes, string[] from)
            => (nodes ?? Array.Empty<UsbNode>())
                .Where(n => Names(n, plan.BindId)
                    && from.Any(f => f.Equals(n.Service ?? string.Empty, StringComparison.OrdinalIgnoreCase))
                    && (string.Equals(n.InstanceId, instanceId, StringComparison.OrdinalIgnoreCase)
                        || !Ds3DriverInstaller.InboxBindHeld(n.InstanceId)))
                .ToList();

        /// <summary>How a bind is made. Package: PadForge's package, signed
        /// on this PC. Inbox: Windows' own winusb.inf, on a PC that refused
        /// PadForge's packages (<see cref="Ds3DriverInstaller.PackageRefused"/>).
        /// None: not at all, because the PC refused the package and Windows
        /// has no inbox driver that does what it does.</summary>
        internal enum BindRoute { Package, Inbox, None }

        /// <summary><para>The route for a bind. Once Windows has refused one
        /// of PadForge's packages for its signature, every package signed
        /// with the same certificate meets the same refusal (0x800B0109
        /// where Code Integrity is enforced, as on the ARM64 Surface Pro), so
        /// none is offered again in that run, the DualShock 3's included.</para>
        ///
        /// <para>A WinUSB bind then goes to Windows' own WinUSB, as the
        /// DualShock 3 does. An xusb22 bind has no inbox route: xusb22.inf
        /// does not name these IDs. Nor do a keyboard or mouse taken from
        /// Windows: when PadForge is not running, the give-back task returns
        /// them by removing PadForge's package (GiveBackRun,
        /// RemovePackagesBinding), and a binding that came with no package
        /// would leave the keyboard or mouse on WinUSB.</para></summary>
        internal static BindRoute RouteFor(BindPlan plan, OptInKind? kind, bool packageRefused)
        {
            if (!packageRefused) return BindRoute.Package;
            if (plan.Driver != BindDriver.WinUsb) return BindRoute.None;
            if (kind is OptInKind.Keyboard or OptInKind.Mouse) return BindRoute.None;
            return BindRoute.Inbox;
        }

        /// <summary>Whether the auto-bind leaves a node alone without owing
        /// it a retry: a node whose inbox bind failed this run
        /// (<see cref="Ds3DriverInstaller.InboxBindHeld"/>), since each
        /// attempt drops the device and puts it back, or a plan with no route
        /// on this PC. A click on the Devices page still tries.</summary>
        internal static bool AutoBindLeaves(in UsbNode node, BindPlan plan, bool packageRefused)
            => Ds3DriverInstaller.InboxBindHeld(node.InstanceId)
               || RouteFor(plan, KindOfId(plan.BindId), packageRefused) == BindRoute.None;

        /// <summary>The inbox route over the nodes the plan's ID names, each
        /// put on Windows' own WinUSB by <paramref name="bindNode"/>. Done
        /// when <paramref name="landed"/> says <paramref name="asked"/>, the
        /// chosen node, is on WinUSB with PadForge's interface active, which
        /// Windows takes a moment to do, so it is asked for up to 5 seconds.
        /// Otherwise every node goes back to its own driver
        /// (<paramref name="putBack"/>), and the one that failed, which is
        /// the answer, is held from the auto-bind for the run. The others are
        /// further controllers of the model and are offered a bind again. A
        /// bind that lands releases its nodes and answers null.</summary>
        internal static string BindInbox(string asked, IReadOnlyList<string> nodeIds, Func<string, bool> bindNode,
            Func<bool> landed, Action<string> putBack, Action<int> sleep)
        {
            string failed = nodeIds.FirstOrDefault(id => !bindNode(id)) ?? (Landed() ? null : asked);
            if (failed == null)
            {
                Ds3DriverInstaller.NoteInboxBind(nodeIds, landed: true);
                return null;
            }
            foreach (string id in nodeIds) putBack(id);
            Ds3DriverInstaller.NoteInboxBind(new[] { failed }, landed: false);
            return failed;

            bool Landed()
            {
                for (int i = 0; i < 20; i++)
                {
                    if (landed()) return true;
                    sleep(250);
                }
                return false;
            }
        }

        /// <summary>The GUID the vendor package and the inbox route write,
        /// in the form DeviceInterfaceGUIDs holds.</summary>
        internal static string InterfaceGuidValue => "{" + InterfaceGuid.ToString().ToUpperInvariant() + "}";

        /// <summary>True for a node PadForge bound to Windows' own WinUSB
        /// through the vendor route: winusb.inf itself, with the vendor GUID
        /// in DeviceInterfaceGUIDs. Another program's binding to winusb.inf
        /// names its own GUID, and PadForge's package has an oem INF.</summary>
        internal static bool IsInboxBinding(string service, string infPath, IEnumerable<string> interfaceGuids)
            => Ds3DriverInstaller.IsPadForgeInboxBinding(service, infPath, interfaceGuids, InterfaceGuidValue);

        /// <summary>Why a bind is not made.</summary>
        internal enum BindRefusal
        {
            None,
            /// <summary>A node the ID names is on a driver the bind takes
            /// no node from.</summary>
            AnotherDriver,
            /// <summary>Another device of the model is plugged in and would
            /// be moved with the chosen one.</summary>
            OthersPluggedIn,
        }

        /// <summary>Whether a kind is bound one device at a time. A
        /// TouchSense mouse or any mouse stops being Windows' pointer once
        /// it is bound, and a keyboard stops typing (#549), which each
        /// one's confirm says of the one device the user chose, so the bind
        /// is not made while it would take another of the model along. The
        /// other kinds are read by PadForge either way and lose nothing the
        /// user was not told.</summary>
        internal static bool BindsOneDeviceAtATime(OptInKind kind)
            => kind is OptInKind.TouchSenseMouse or OptInKind.Keyboard or OptInKind.Mouse;

        /// <summary>
        /// Whether a bind of this plan may be made, read from the present
        /// nodes alone, before anything is staged. The forced update takes
        /// EVERY present node the plan's ID names, whichever one was
        /// chosen, so:
        ///
        /// <para>A node of the ID on a driver the bind takes no node from
        /// would go with it. The ID is refused instead, as the DS3 bind
        /// refuses a pad a third-party driver owns.</para>
        ///
        /// <para>For a kind bound one device at a time
        /// (<see cref="BindsOneDeviceAtATime"/>), another node of the ID
        /// that sits on a driver the bind takes nodes from would be moved
        /// too, though nobody chose it and nothing read what it declares.
        /// A node already on the bind's own driver changes nothing: it is
        /// restarted on the driver it has. The kind is the caller's when it
        /// names one: a keyboard's ID belongs to no row of
        /// <see cref="OptIns"/>, so <see cref="KindOfId"/> cannot say it.</para>
        /// </summary>
        internal static BindRefusal WhyNotBind(BindPlan plan, string instanceId, IReadOnlyList<UsbNode> nodes,
            string[] from, out string why, OptInKind? kind = null)
        {
            why = null;
            bool xusb = plan.Driver == BindDriver.Xusb22;
            string service = xusb ? "xusb22" : "WINUSB";
            from ??= xusb ? new[] { "" } : new[] { "", "HidUsb" };
            bool oneAtATime = (kind ?? KindOfId(plan.BindId)) is OptInKind known && BindsOneDeviceAtATime(known);
            if (nodes == null) return BindRefusal.None;
            // The other driver first, whatever the order of the nodes: it
            // is the refusal that unplugging nothing of the user's cures.
            foreach (var n in nodes)
            {
                if (!Names(n, plan.BindId)) continue;
                string s = n.Service ?? string.Empty;
                if (!from.Any(f => f.Equals(s, StringComparison.OrdinalIgnoreCase))
                    && !s.Equals(service, StringComparison.OrdinalIgnoreCase))
                {
                    why = $"{plan.Name}: {n.InstanceId} is on {s}, so {plan.BindId} stays as it is.";
                    return BindRefusal.AnotherDriver;
                }
            }
            if (!oneAtATime) return BindRefusal.None;
            foreach (var n in nodes)
            {
                if (!Names(n, plan.BindId) || string.Equals(n.InstanceId, instanceId, StringComparison.OrdinalIgnoreCase)) continue;
                string s = n.Service ?? string.Empty;
                if (!from.Any(f => f.Equals(s, StringComparison.OrdinalIgnoreCase))) continue;
                why = $"{plan.Name}: {n.InstanceId} is plugged in too and would move with {instanceId}, so {plan.BindId} stays as it is.";
                return BindRefusal.OthersPluggedIn;
            }
            return BindRefusal.None;
        }

        // ── The calls that change the PC ──────────────────────────────────
        //
        // Signing a package, stocking it, forcing it onto a node and
        // removing it. Each asks NoDriverChangesForTest itself, as Bind and
        // Restore do at their start, so in the test host no path through
        // this class reaches one of them.

        private static bool SignPackage(string directory, string catalog, Action<string> log)
            => !NoDriverChangesForTest && Ds3DriverInstaller.SignDriverPackage(directory, catalog, log);

        private static bool StockPackage(string inf, out bool reboot)
        {
            reboot = false;
            return !NoDriverChangesForTest && Devcon.Install(inf, out reboot);
        }

        private static bool ForceDriver(string bindId, string inf)
            => !NoDriverChangesForTest
               && UpdateDriverForPlugAndPlayDevices(IntPtr.Zero, bindId, inf,
                   INSTALLFLAG_FORCE | INSTALLFLAG_NONINTERACTIVE, out _);

        /// <summary>Stocks a package its vendor signed and forces it onto
        /// the nodes <paramref name="bindId"/> names, as Bind does with a
        /// package signed on this PC (#521: Force Dimension's Falcon
        /// package). The caller checks first that every such node has no
        /// driver, this class's rule, and polls the nodes afterward, since a
        /// forced update that refuses can follow a stock that already bound
        /// them. False when Windows did not stock the package, which is also
        /// the answer when the user declines Windows' prompt to trust the
        /// publisher.</summary>
        internal static bool InstallSignedPackage(string inf, string bindId, Action<string> log)
        {
            if (!StockPackage(inf, out bool reboot))
            {
                log?.Invoke($"DiInstallDriver declined {inf}.");
                return false;
            }
            if (reboot) log?.Invoke($"Windows asked for a restart after installing {inf}.");
            if (!ForceDriver(bindId, inf))
                log?.Invoke($"Forced bind for {bindId} returned err={Marshal.GetLastWin32Error()}.");
            return true;
        }

        /// <summary>Removes every package of PadForge's that binds this ID. True
        /// when none is left, none there at all included.</summary>
        internal static bool RemovePackagesBinding(string bindId, Action<string> log, string infFolder = null)
        {
            string folder = infFolder ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "INF");
            bool clear = true;
            foreach (string path in Directory.GetFiles(folder, "oem*.inf"))
            {
                string inf = Path.GetFileName(path);
                try
                {
                    if (!IsPackageOf(File.ReadAllText(path), bindId)) continue;
                    // RemovePackage asks NoDriverChangesForTest itself.
                    RemovePackage(inf, path);
                    if (File.Exists(path)) clear = false;
                    log($"{inf} binds {bindId}, and {(clear ? "was removed" : "is still there")}.");
                }
                catch (Exception ex)
                {
                    clear = false;
                    log($"{inf} could not be read or removed: {ex.Message}");
                }
            }
            return clear;
        }

        /// <summary>Whether an INF is a package of PadForge's binding this ID: the
        /// catalog's line, and the ID ending its line, so an interface's package
        /// is not taken for its device's.</summary>
        internal static bool IsPackageOf(string inf, string bindId)
        {
            bool ours = false, binds = false;
            foreach (string line in inf.Split('\n'))
            {
                string text = line.TrimEnd();
                if (string.Equals(text, "CatalogFile = " + CatalogName, StringComparison.OrdinalIgnoreCase)) ours = true;
                if (text.EndsWith("USB_Install, " + bindId, StringComparison.OrdinalIgnoreCase)) binds = true;
            }
            return ours && binds;
        }

        private static void RemovePackage(string inf, string path)
        {
            if (NoDriverChangesForTest) return;
            Devcon.DeleteDriver(inf, path, forceDelete: true);
        }

        /// <summary>Closes the one handle PadForge itself can hold on a
        /// node, before Windows is asked to change that node's driver: the
        /// WinUSB handle of a TouchSense mouse it reads (#494). Windows
        /// restarts a node to give it another driver, and a handle held
        /// open to the node keeps it from restarting. The hold this returns
        /// lasts until the caller's wait for the new driver is over: the
        /// device pass looks for bound mice every second and would open
        /// the mouse again in the middle of the switch. The mouse's row
        /// retires with the handle and comes back a few seconds later if
        /// the mouse is still bound. This rests on how Windows treats any
        /// device in use: no run on a bound mouse stands behind it.</summary>
        private static IDisposable LetGoOf(string instanceId)
            => PadForge.Common.Input.Peripherals.TouchSenseChannels.Shared.Hold(instanceId);

        /// <summary>True when an interface with PadForge's GUID is active on
        /// the node, so winusb.sys serves it now. A service name alone also
        /// names a device that failed to start. This is the DS3 bind's proof
        /// (Ds3DriverInstaller.HasActiveWinUsbInterface), matched to the node
        /// by its instance ID, which the interface path carries with # for
        /// each backslash.</summary>
        internal static bool HasActiveInterface(string instanceId) => HasActiveInterface(instanceId, InterfaceGuid);

        /// <summary>True for a device path that is the interface PadForge's
        /// package registers, the path of a row PadForge reads over WinUSB
        /// itself: a bound TouchSense mouse's (#494) or keyboard's (#549).
        /// Windows sees no such device as a mouse or keyboard, so neither
        /// the input hooks nor HidHide has anything of it to act on.</summary>
        internal static bool IsOwnInterfacePath(string path)
        {
            if (string.IsNullOrEmpty(path)) return false;
            int hash = path.LastIndexOf('#');
            return hash >= 0 && hash + 1 < path.Length
                   && Guid.TryParse(path.Substring(hash + 1), out var guid) && guid == InterfaceGuid;
        }

        internal static bool HasActiveInterface(string instanceId, Guid interfaceGuid)
            => NamesNode(ActiveInterfacePaths(interfaceGuid), instanceId);

        /// <summary>Whether one of the interface paths is the node's. A
        /// path carries its node's instance ID with # for each backslash,
        /// and a # after it, so the node on port 2 of a hub is never taken
        /// for the one on port 21.</summary>
        internal static bool NamesNode(IEnumerable<string> interfacePaths, string instanceId)
        {
            if (interfacePaths == null || string.IsNullOrEmpty(instanceId)) return false;
            string token = instanceId.Replace('\\', '#') + "#";
            foreach (string path in interfacePaths)
                if (path != null && path.IndexOf(token, StringComparison.OrdinalIgnoreCase) >= 0) return true;
            return false;
        }

        /// <summary>The path of every present interface with this GUID that
        /// is active now, or null when the device information set could not
        /// be built, kept apart from "none present" so one failed SetupAPI
        /// call never reads as every device unplugged. Active only: a
        /// registration outlives the driver that made it, so a node Windows
        /// took back still lists its interface (the stale path the
        /// DualShock 3 finder skips, Ds3DirectService.cs:1648-1653).</summary>
        internal static List<string> ActiveInterfacePaths(Guid interfaceGuid)
        {
            var guid = interfaceGuid;
            IntPtr set = SetupDiGetClassDevsGuid(ref guid, IntPtr.Zero, IntPtr.Zero, DIGCF_PRESENT | DIGCF_DEVICEINTERFACE);
            if (set == IntPtr.Zero || set == new IntPtr(-1)) return null;
            var paths = new List<string>();
            try
            {
                var iface = new SP_DEVICE_INTERFACE_DATA { cbSize = Marshal.SizeOf<SP_DEVICE_INTERFACE_DATA>() };
                for (int i = 0; SetupDiEnumDeviceInterfaces(set, IntPtr.Zero, ref guid, i, ref iface); i++)
                {
                    if ((iface.Flags & SPINT_ACTIVE) == 0) continue;
                    int required = 0;
                    SetupDiGetDeviceInterfaceDetailW(set, ref iface, IntPtr.Zero, 0, ref required, IntPtr.Zero);
                    if (required <= 0) continue;
                    IntPtr detail = Marshal.AllocHGlobal(required);
                    try
                    {
                        Marshal.WriteInt32(detail, IntPtr.Size == 8 ? 8 : 6);
                        if (SetupDiGetDeviceInterfaceDetailW(set, ref iface, detail, required, ref required, IntPtr.Zero))
                        {
                            string path = Marshal.PtrToStringUni(detail + 4);
                            if (!string.IsNullOrEmpty(path)) paths.Add(path);
                        }
                    }
                    finally
                    {
                        Marshal.FreeHGlobal(detail);
                    }
                }
                return paths;
            }
            finally
            {
                SetupDiDestroyDeviceInfoList(set);
            }
        }

        /// <summary>Whether one of the node's hardware or compatible IDs is
        /// exactly <paramref name="id"/>, the match
        /// UpdateDriverForPlugAndPlayDevices makes.</summary>
        internal static bool Names(in UsbNode node, string id)
            => (node.HardwareIds != null && node.HardwareIds.Any(h => h.Equals(id, StringComparison.OrdinalIgnoreCase)))
               || HasCompatibleId(node, id);

        /// <summary>The node's bound service, "" with no driver, or null when
        /// the node cannot be read.</summary>
        internal static string ServiceOf(string instanceId)
        {
            try
            {
                var dev = PnPDevice.GetDeviceByInstanceId(instanceId, DeviceLocationFlags.Normal);
                return dev.GetProperty<string>(DevicePropertyKey.Device_Service) ?? string.Empty;
            }
            catch { return null; }
        }

        // ── Enumeration ────────────────────────────────────────────────────
        //
        // Every present node of the USB enumerator in one SetupAPI pass, all
        // classes, as libwdi lists devices (libwdi.c:909-1035).

        internal static List<UsbNode> ListPresentUsbNodes()
        {
            var nodes = new List<UsbNode>();
            IntPtr set = SetupDiGetClassDevsW(IntPtr.Zero, "USB", IntPtr.Zero, DIGCF_PRESENT | DIGCF_ALLCLASSES);
            if (set == IntPtr.Zero || set == new IntPtr(-1)) return nodes;
            try
            {
                var dev = new SP_DEVINFO_DATA { cbSize = Marshal.SizeOf<SP_DEVINFO_DATA>() };
                for (int i = 0; SetupDiEnumDeviceInfo(set, i, ref dev); i++)
                {
                    string id = InstanceIdOf(set, ref dev);
                    if (!TryParseUsbInstanceId(id, out ushort vid, out ushort pid, out int mi))
                        continue;
                    string[] service = MultiString(set, ref dev, SPDRP_SERVICE);
                    nodes.Add(new UsbNode(id, vid, pid, mi,
                        service.Length > 0 ? service[0] : string.Empty,
                        MultiString(set, ref dev, SPDRP_HARDWAREID),
                        MultiString(set, ref dev, SPDRP_COMPATIBLEIDS)));
                }
            }
            finally
            {
                SetupDiDestroyDeviceInfoList(set);
            }
            return nodes;
        }

        private static string InstanceIdOf(IntPtr set, ref SP_DEVINFO_DATA dev)
        {
            var buffer = new char[512];
            return SetupDiGetDeviceInstanceIdW(set, ref dev, buffer, buffer.Length, out int needed) && needed > 0
                ? new string(buffer, 0, Math.Min(needed, buffer.Length)).TrimEnd('\0')
                : null;
        }

        /// <summary>A REG_SZ or REG_MULTI_SZ property as its strings. None
        /// when the node has no such property, as a driverless node has no
        /// service.</summary>
        private static string[] MultiString(IntPtr set, ref SP_DEVINFO_DATA dev, uint prop)
        {
            SetupDiGetDeviceRegistryPropertyW(set, ref dev, prop, out _, null, 0, out uint needed);
            if (needed == 0 || needed > 16384) return Array.Empty<string>();
            var buffer = new byte[needed];
            if (!SetupDiGetDeviceRegistryPropertyW(set, ref dev, prop, out _, buffer, needed, out _))
                return Array.Empty<string>();
            return Encoding.Unicode.GetString(buffer)
                .Split('\0', StringSplitOptions.RemoveEmptyEntries);
        }

        private const int SPINT_ACTIVE = 0x1;
        private const int DIGCF_PRESENT = 0x2;
        private const int DIGCF_ALLCLASSES = 0x4;
        private const int DIGCF_DEVICEINTERFACE = 0x10;
        private const uint SPDRP_HARDWAREID = 0x01;
        private const uint SPDRP_COMPATIBLEIDS = 0x02;
        private const uint SPDRP_SERVICE = 0x04;
        private const uint INSTALLFLAG_FORCE = 0x1;
        private const uint INSTALLFLAG_NONINTERACTIVE = 0x4;

        [StructLayout(LayoutKind.Sequential)]
        private struct SP_DEVINFO_DATA
        {
            public int cbSize;
            public Guid ClassGuid;
            public uint DevInst;
            public IntPtr Reserved;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct SP_DEVICE_INTERFACE_DATA
        {
            public int cbSize;
            public Guid InterfaceClassGuid;
            public int Flags;
            public IntPtr Reserved;
        }

        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr SetupDiGetClassDevsW(IntPtr classGuid, string enumerator, IntPtr hwndParent, int flags);

        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "SetupDiGetClassDevsW")]
        private static extern IntPtr SetupDiGetClassDevsGuid(ref Guid classGuid, IntPtr enumerator, IntPtr hwndParent, int flags);

        [DllImport("setupapi.dll", SetLastError = true)]
        private static extern bool SetupDiEnumDeviceInterfaces(
            IntPtr set, IntPtr devInfo, ref Guid interfaceGuid, int index, ref SP_DEVICE_INTERFACE_DATA data);

        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool SetupDiGetDeviceInterfaceDetailW(
            IntPtr set, ref SP_DEVICE_INTERFACE_DATA data, IntPtr detail, int detailSize, ref int required, IntPtr devInfo);

        [DllImport("setupapi.dll", SetLastError = true)]
        private static extern bool SetupDiEnumDeviceInfo(IntPtr set, int index, ref SP_DEVINFO_DATA data);

        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool SetupDiGetDeviceInstanceIdW(
            IntPtr set, ref SP_DEVINFO_DATA data, char[] id, int size, out int required);

        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool SetupDiGetDeviceRegistryPropertyW(
            IntPtr set, ref SP_DEVINFO_DATA data, uint prop, out uint regType,
            byte[] buffer, uint size, out uint required);

        [DllImport("setupapi.dll")]
        private static extern bool SetupDiDestroyDeviceInfoList(IntPtr set);

        [DllImport("newdev.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool UpdateDriverForPlugAndPlayDevices(
            IntPtr hwndParent, string hardwareId, string fullInfPath, uint installFlags, out bool rebootRequired);
    }
}
