using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Threading;
using Microsoft.Win32;
using Nefarius.Utilities.DeviceManagement.Extensions;
using Nefarius.Utilities.DeviceManagement.PnP;

namespace PadForge.Services
{
    /// <summary>
    /// Installs and arms the Nefarius BthPS3 (L2CAP profile) + BthPS3PSM (BTHUSB lower
    /// class filter) drivers so a DualShock 3 can connect over the shared radio, and
    /// binds the docked pad to WinUSB so its magic sixpair report can be sent. Same
    /// eight-step, reboot-free sequence BthPS3's own MSI performs, but driven from the
    /// always-elevated app with the drivers embedded (no MSI, no DsHidMini). Every
    /// step is grounded in BthPS3's installer (BthPS3Installer/CustomActions.cs) and
    /// the drivers' own INFs.
    ///
    /// The critical detail vs. a naive install: a USB radio is re-enumerated with
    /// UsbPnPDevice.CyclePort() (IOCTL_USB_HUB_CYCLE_PORT), NOT Disable/Enable, which
    /// would leave the devnode flagged CM_PROB_NEED_RESTART (pending reboot). A radio
    /// on any other bus has its node removed and enumerated again, as BthPS3's setup
    /// does for a BthMini radio (<see cref="RestartRadioStack"/>). The
    /// profile driver ships RawPDO=0/ExclusivePDO=1; the DsHidMini-less raw reader
    /// needs RawPDO=1 (enumerate with no function driver) and ExclusivePDO=0 (shared
    /// open), so those are rewritten.
    /// </summary>
    internal static partial class Ds3DriverInstaller
    {
        // Bluetooth device setup class (BthPS3PSM registers as its lower filter).
        private static readonly Guid BluetoothClass = new Guid("e0cbf06c-cd8b-4647-bb8a-263b43f0f974");
        // Radio device-interface GUID (robust radio locate, HostRadio.cs:134).
        internal static readonly Guid RadioInterface = new Guid("92383b0e-f90e-4ac9-8d44-8c2d0d0ebda2");
        // BTHPS3_SERVICE_GUID name (BthPS3.h:81) - advertising this service (via the
        // by-ref BthPs3ServiceGuidLocal below) spawns the profile PDO.
        private const string BthPs3ServiceName = "BthPS3Service";

        private const string BthPs3ParamsKey =
            @"SYSTEM\CurrentControlSet\Services\BthPS3\Parameters";

        // PSM filter control IOCTLs (BthPS3.h:400-405). Both take a 4-byte
        // { ULONG DeviceIndex } input; DeviceIndex is the plain index into the
        // filter's per-radio collection. A bad index completes with
        // STATUS_NO_SUCH_DEVICE (Sideband.c:317), surfaced as
        // ERROR_NO_SUCH_DEVICE, which ends the multi-radio sweep.
        private const uint IOCTL_BTHPS3PSM_ENABLE_PSM_PATCHING = 0x2AAC04;
        private const uint IOCTL_BTHPS3PSM_DISABLE_PSM_PATCHING = 0x2AAC08;
        private const int ERROR_NO_SUCH_DEVICE = 433;
        private const string PsmControlPath = @"\\.\BthPS3PSMControl";

        /// <summary>Set by the test assembly for the life of its process
        /// (PadForge.Tests Ds3DriverOffLimits), never by the app. The work
        /// of this class is done to the PC: driver packages installed and
        /// forced onto a device, a class filter registered, the Bluetooth
        /// radio cycled or toggled, device nodes removed, a profile service
        /// advertised, BthPS3 and BTHPORT registry keys written, owned and
        /// deleted, the PSM filter armed and disarmed, a signing certificate
        /// added to the machine stores, a driver package signed. While this
        /// is set, none of it happens: each of those members returns or
        /// throws as a failed call would, and so does the pairing ceremony's
        /// own open of a controller (Ds3PairingService). Reads are as they
        /// were. False in production, where every path is as it was.</summary>
        internal static bool OffLimitsForTest;

        private static readonly PsmPatchCoordinator PsmCoordinator = new(
            ReadPsmPatchSnapshot,
            () => SetPsmPatchingCore(false, null, 0),
            PsmStackIsAbsent,
            () => Ds3PairingService.ReconcilePsmPatchForCrashSafety("wii-scan-end"));

        internal static PsmPatchCoordinator.Suspension SuspendPsmEnablingForWii() => PsmCoordinator.Suspend();

        private static bool PsmStackIsAbsent()
        {
            // A missing endpoint is expected on an inbox-only Bluetooth stack.
            // Registry failures propagate to verification as an unknown state.
            using var profile = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\BthPS3");
            using var filter = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\BthPS3PSM");
            return profile == null && filter == null;
        }

        // ── public entry points used by Ds3PairingService ────────────────────────

        /// <summary><para>Installs + arms the BthPS3 stack if it isn't already
        /// present. Idempotent: when the service already runs it only
        /// reconciles the two consumer registry values. Returns true when the
        /// stack is operable.</para>
        ///
        /// <para>The stack is TWO drivers and the guard asks about both. It
        /// used to ask only whether the BthPS3 profile service existed, so a
        /// machine that got the profile driver and not the PSM filter stayed
        /// that way permanently: every later call short-circuited on the half
        /// that was present. That state is not hypothetical, it is what
        /// discussion #283's log shows, `patching=True` immediately followed
        /// by `PSM control device not present`. Without the filter nothing
        /// rewrites the DS3's reserved PSMs, so the pad can never reach the
        /// profile driver and Bluetooth silently never works.</para></summary>
        public static bool EnsureInstalled(Action<string> log)
        {
            if (OffLimitsForTest) return false;
            try { return EnsureInstalledNow(log); }
            finally { ForgetBthPs3Packages(); }
        }

        private static bool EnsureInstalledNow(Action<string> log)
        {
            try
            {
                if (IsProfileDriverInstalled())
                {
                    EnsureConsumerParams();       // keep RawPDO=1/ExclusivePDO=0 if a prior install set them wrong
                    if (!IsPsmFilterPresent())
                        RepairPsmFilter(log);
                    // (#204) A machine that installed an earlier bundle keeps
                    // that driver forever unless something re-runs the INFs,
                    // so an older installed package is upgraded in place here.
                    // 2.12.0 closed the remote-disconnect use-after-free
                    // behind the July 10 bugcheck. 3.0.0 attaches the filter
                    // to BTHX radios too, so a PCIe or UART Bluetooth adapter
                    // stops failing the profile PDO with code 31.
                    UpgradeInstalledDriversIfOlder(log);
                    EnsurePsmPatch(log);
                    return true;
                }

                // Heal the shell an older build could leave behind: a
                // Services\BthPS3 key with no ImagePath, created as a side
                // effect of writing Parameters before the driver existed.
                // Machines already in that state cannot recover on their own,
                // because nothing else ever removes it and the install below
                // is what would have replaced it. Gated on the exact damaged
                // shape, so a real installed service is never touched.
                if (HasOrphanedBthPs3Key())
                {
                    log("Clearing an incomplete PlayStation Bluetooth registration.");
                    try
                    {
                        Registry.LocalMachine.DeleteSubKeyTree(
                            @"SYSTEM\CurrentControlSet\Services\BthPS3", throwOnMissingSubKey: false);
                    }
                    catch (Exception ex) { log("Could not clear it: " + ex.Message); }
                }

                log("Installing PlayStation Bluetooth drivers (one time)...");
                string dir = ExtractDrivers();

                // 1. filter INF (driver store + BthPS3PSM kernel service)
                InstallInf(Path.Combine(dir, "BthPS3PSM", "BthPS3PSM.inf"), log);
                // 2. register it as the Bluetooth-class lower filter
                DeviceClassFilters.AddLower(BluetoothClass, "BthPS3PSM");
                log("Registered PSM filter.");
                // 3. reboot-free radio re-enumeration so the filter attaches
                CycleBluetoothRadio(log);
                // 4/5. profile driver + raw-PDO placeholder into the store
                InstallInf(Path.Combine(dir, "BthPS3", "BthPS3.inf"), log);
                InstallInf(Path.Combine(dir, "BthPS3", "BthPS3_PDO_NULL_Device.inf"), log);
                // 6. consumer registry (raw, shared)
                EnsureConsumerParams();
                // 7. advertise the profile service -> spawns the PDO, loads BthPS3.sys
                bool advertised = EnableBthPs3Service(log);
                if (!advertised)
                {
                    // One retry after a fresh cycle: the advertisement is the
                    // step that creates the profile driver's PDO, so skipping
                    // it silently leaves an install that can never carry a pad.
                    CycleBluetoothRadio(log);
                    advertised = EnableBthPs3Service(log);
                }
                // Params again, now that the service certainly exists. Step 6
                // lands them on this machine (proof: the INF's own defaults are
                // RawPDO 0 / ExclusivePDO 1 and a healthy install reads 1 / 0,
                // so our write came after the INF's AddReg), but that depends
                // on step 4 having created the service, and the raw-PDO reader
                // is dead if the override is ever missed. Idempotent, and now
                // gated on the service being real, so it cannot fabricate a key.
                EnsureConsumerParams();
                // 8. arm the PSM patch (belt-and-suspenders; AutoEnableFilter also does it)
                EnsurePsmPatch(log);

                // The BthPS3 SERVICE is created by PnP matching bthps3.inf to
                // the PDO the advertisement spawns, and that is ASYNCHRONOUS:
                // checking synchronously raced it and declared failure on an
                // install that was seconds from succeeding. Wait, and when the
                // PDO does not materialize at all, cycle the radio and wait
                // again, because on hardware whose port cycle was refused the
                // radio has not re-enumerated since the filter registration
                // and the advertisement (the arcade-PC MT7925 case: a manual
                // adapter toggle was what let the service appear).
                bool ok = WaitForCondition(() => IsServiceInstalled("BthPS3"), 10000, 500);
                if (!ok)
                {
                    log("Profile driver has not attached yet; re-enumerating the radio.");
                    CycleBluetoothRadio(log);
                    ok = WaitForCondition(() => IsServiceInstalled("BthPS3"), 15000, 500);
                }
                if (!ok)
                {
                    log(advertised
                        ? "Driver install did not register the service."
                        : "The profile service could not be advertised, so no PlayStation "
                          + "Bluetooth driver was created and the pad cannot connect.");
                    return false;
                }
                // NOW write the consumer params, and not before. This is the
                // first moment the service key genuinely exists: PnP creates it
                // when the advertised PDO matches the INF, which is
                // asynchronous, so both earlier calls hit the "service is not
                // installed" guard and wrote NOTHING on a clean machine. The
                // INF's own default is RawPDO=0, which means the child PDO
                // wants a function driver; the only INF that could serve it
                // matches the bare BTHPS3BUS GUID while the child reports
                // ...&Dev&VID_054C&PID_0268 with no compatible ID, so nothing
                // matches and the child dies at CM_PROB_FAILED_INSTALL. No
                // device interface, nothing for the reader to open, and the pad
                // flashes forever. A SECOND pairing worked only because by then
                // the service existed and this write finally landed.
                bool paramsChanged = EnsureConsumerParams();
                if (paramsChanged)
                {
                    // BthPS3 reads these when it builds the child, so the pad
                    // must arrive AFTER the override is in place. Re-enumerate
                    // so the running driver picks it up rather than carrying
                    // the INF defaults until something else cycles the radio.
                    log("Applying raw-PDO settings; re-enumerating the radio.");
                    CycleBluetoothRadio(log);
                }

                // The service key is not readiness. Patching is what routes
                // the pad's PSM to BthPS3, and it can only be armed once the
                // filter has re-attached after the install's own radio cycle.
                if (EnsurePsmPatch(log) == 0)
                {
                    log("PSM patching could not be armed, so the pad would be refused over Bluetooth.");
                    return false;
                }
                log("Bluetooth drivers installed.");
                return true;
            }
            catch (Exception ex) { log("Driver install failed: " + ex.Message); return false; }
        }

        /// <summary>True when the PSM filter's control device is open-able,
        /// which is the only proof that BthPS3PSM is both installed AND
        /// attached to a radio. The service key alone is not: the filter can
        /// be registered and still not loaded, and it is the loaded filter
        /// that rewrites the DS3's PSMs.</summary>
        public static bool IsPsmFilterPresent()
        {
            IntPtr h = CreateFile(PsmControlPath, GENERIC_READ | GENERIC_WRITE, FILE_SHARE_RW,
                IntPtr.Zero, OPEN_EXISTING, FILE_FLAG_NO_BUFFERING | FILE_FLAG_WRITE_THROUGH, IntPtr.Zero);
            if (h == INVALID_HANDLE) return false;
            CloseHandle(h);
            return true;
        }

        /// <summary><para>Re-runs the filter half of the install: driver
        /// package, class lower-filter registration, and the radio
        /// re-enumeration that makes it attach. Called only when the control
        /// device is absent, because the radio cycle drops every live
        /// Bluetooth device and must never run on a healthy machine.</para></summary>
        private static void RepairPsmFilter(Action<string> log)
        {
            if (OffLimitsForTest) return;
            log("PSM filter is missing from a half-installed stack; repairing.");
            try
            {
                string dir = ExtractDrivers();
                InstallInf(Path.Combine(dir, "BthPS3PSM", "BthPS3PSM.inf"), log);
                DeviceClassFilters.AddLower(BluetoothClass, "BthPS3PSM");
                CycleBluetoothRadio(log);
                log(IsPsmFilterPresent()
                    ? "PSM filter repaired."
                    // Retraction (4e1ce387): the filter cannot wedge
                    // permanently, so never prescribe a reboot here. The
                    // ceremony's own filter-absent message is the correct
                    // guidance and this is now its twin.
                    : "PSM filter still absent after repair. Toggle Bluetooth off and on, then try again.");
            }
            catch (Exception ex) { log("PSM filter repair failed: " + ex.Message); }
        }

        // ── WinUSB package signing (local machine, like HIDMaestro) ──────────
        //
        // The DS3's magic reports (0xF4 enable, 0xF2/0xF5 sixpair) are not in
        // its HID descriptor, so the inbox HID stack rejects them and the pad
        // has to be bound to inbox winusb.sys through an INF of ours. Windows
        // will not install a driver package whose catalog does not chain to a
        // root the machine trusts, and PadForge cannot buy or earn a code
        // signing certificate.
        //
        // So the package is signed ON THE MACHINE THAT INSTALLS IT, which is
        // exactly what HIDMaestro already does for its own drivers. PadForge
        // owns every part of it: its own certificate, and its own catalog
        // and signature, written in this process through the Windows
        // functions Inf2Cat and signtool call (DriverPackageCatalog). Through
        // HIDMaestro 2.2.0 this step ran the Inf2Cat.exe and signtool.exe
        // HIDMaestro staged for its driver. HIDMaestro 2.3.0 carries neither.
        //
        // Shipping a pre-signed catalog is what broke: the one in the repo
        // was signed by a prototype certificate that existed on exactly one
        // developer machine, so USB DualShock 3 and the whole pairing
        // ceremony had never worked for anybody else (discussion #283). The
        // catalog is now generated here, per machine, and no signed artifact
        // ships at all.

        private const string Ds3CertSubject = "CN=PadForge DS3 WinUSB";
        private const string Ds3CertFriendlyName = "PadForge DS3 WinUSB";

        /// <summary>Why the last <see cref="EnsureWinUsbBound"/> failed, so
        /// the pairing dialog reports the actual cause. Re-deriving it from
        /// IsWinUsbPackageTrusted blamed the certificate for every failure,
        /// including a missing tool or a rejected INF, which is the same
        /// class of wrong-cause reporting that made #283 undiagnosable.</summary>
        internal static string LastWinUsbFailure => _lastWinUsbFailure;
        private static volatile string _lastWinUsbFailure;

        /// <summary><para>True once Windows has refused one of PadForge's own
        /// WinUSB packages on this PC for its signature, the DualShock 3's or
        /// a vendor controller's (<see cref="VendorUsbDriverInstaller.Bind"/>),
        /// which are signed with the same certificate. An ARM64 Surface Pro with
        /// Memory integrity on refused it with PadForge's certificate in Root
        /// and TrustedPublisher (setupapi.dev.log: "Driver package catalog
        /// file certificate does not belong to Trusted Root Certificates, and
        /// Code Integrity is enforced", 0x800B0109), and libwdi issue 289
        /// records the same refusal on Windows 11 ARM64 for a package x64
        /// installs. That does not change while PadForge runs, so the package
        /// is not offered again until the next start: the auto-bind offered
        /// it every 15 s for as long as the pad stayed plugged in.</para>
        ///
        /// <para>Once refused, the pad goes to Windows' own WinUSB driver
        /// instead (<see cref="BindInboxWinUsb"/>). Only then: the package
        /// path is the one every x64 PC has paired through.</para></summary>
        internal static bool PackageRefused => s_packageRefused;
        private static volatile bool s_packageRefused;

        /// <summary>Notes an error from installing the package and returns
        /// true when it was the signature refusal, which is then
        /// remembered.</summary>
        internal static bool NotePackageInstallError(int err)
        {
            if (!IsPackageRefusal(err)) return false;
            s_packageRefused = true;
            return true;
        }

        /// <summary>True for the signature refusal: an HRESULT of the
        /// certificate facility (0x800Bxxxx, CERT_E_UNTRUSTEDROOT is
        /// 0x800B0109), or 265, which is how UpdateDriverForPlugAndPlayDevices
        /// reports CERT_E_UNTRUSTEDROOT in GetLastError (on the Surface Pro,
        /// "returned err=265" beside setupapi's "exit(00000109)").</summary>
        internal static bool IsPackageRefusal(int err)
            => err == 0x109 || ((uint)err & 0xFFFF0000u) == 0x800B0000u;

        /// <summary>Clears the remembered refusal. For the tests.</summary>
        internal static void ForgetPackageRefusal() => s_packageRefused = false;

        /// <summary>The nodes Windows' own WinUSB did not take, by instance
        /// ID. Each failed attempt drops the pad off its driver and puts it
        /// back, so the auto-bind leaves these alone for the rest of the run
        /// (<see cref="IsUsbPadNeedingWinUsb(Action{string}, string)"/>) and
        /// only a Pair click tries again. A bind that lands releases
        /// them.</summary>
        private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, byte> s_inboxHeld
            = new(StringComparer.OrdinalIgnoreCase);

        internal static bool InboxBindHeld(string instanceId) => s_inboxHeld.ContainsKey(instanceId);

        internal static void NoteInboxBind(IEnumerable<string> instanceIds, bool landed)
        {
            foreach (var id in instanceIds)
                if (landed) s_inboxHeld.TryRemove(id, out _);
                else s_inboxHeld[id] = 0;
        }

        /// <summary>The entry of winusb.inf's class driver list to install,
        /// by hardware ID: "WinUsb Device", USB\MS_COMP_WINUSB, the driver
        /// Microsoft's pick-from-a-list procedure names. Never by position:
        /// the same INF lists the ADB entry, whose HW section writes its own
        /// DeviceInterfaceGUIDs over the one PadForge's reader looks for.
        /// -1 when the list has no such entry.</summary>
        internal static int PickInboxWinUsbDriver(IReadOnlyList<string> hardwareIds)
        {
            for (int i = 0; i < hardwareIds.Count; i++)
                if (string.Equals(hardwareIds[i], InboxWinUsbHardwareId, StringComparison.OrdinalIgnoreCase))
                    return i;
            return -1;
        }

        private const string InboxWinUsbHardwareId = @"USB\MS_COMP_WINUSB";

        /// <summary>Ensures a PadForge code-signing certificate exists in
        /// LocalMachine\My and is trusted in Root + TrustedPublisher, and
        /// returns its thumbprint. Ten-year validity, generated once per
        /// machine, private key never leaves it.</summary>
        internal static string EnsureSigningCertificate()
        {
            using (var my = new X509Store(StoreName.My, StoreLocation.LocalMachine))
            {
                my.Open(OpenFlags.ReadOnly);
                var all = my.Certificates;
                try
                {
                    string usable = UsableSigningThumbprint(
                        all.Find(X509FindType.FindBySubjectDistinguishedName, Ds3CertSubject, false), DateTime.Now);
                    if (usable != null) return usable;
                }
                finally { CloseAll(all); }
            }
            // The test host adds no certificate to this PC's stores.
            if (OffLimitsForTest)
                throw new InvalidOperationException("The test host adds no certificate to this PC's stores.");

            using var rsa = RSA.Create(2048);
            var req = new CertificateRequest(Ds3CertSubject, rsa,
                HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            req.CertificateExtensions.Add(new X509KeyUsageExtension(
                X509KeyUsageFlags.DigitalSignature, critical: false));
            // Code Signing EKU: without it Windows will not accept the
            // catalog this certificate signs.
            req.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(
                new OidCollection { new Oid("1.3.6.1.5.5.7.3.3") }, critical: false));
            req.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(
                req.PublicKey, critical: false));

            using var fresh = req.CreateSelfSigned(
                DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(10));
            fresh.FriendlyName = Ds3CertFriendlyName;

            // Re-import with PersistKeySet + MachineKeySet so the private key
            // lands in the machine key store. Every later bind, in this run
            // and the next, reads the certificate back from LocalMachine\My
            // to sign with it (SigningCertificate), and a cert added straight
            // from CreateSelfSigned has an ephemeral key that is gone by
            // then.
            using var persisted = X509CertificateLoader.LoadPkcs12(
                fresh.Export(X509ContentType.Pfx, ""), "",
                X509KeyStorageFlags.PersistKeySet | X509KeyStorageFlags.MachineKeySet
                | X509KeyStorageFlags.Exportable);
            persisted.FriendlyName = Ds3CertFriendlyName;

            foreach (var name in new[] { StoreName.My, StoreName.Root, StoreName.TrustedPublisher })
            {
                using var store = new X509Store(name, StoreLocation.LocalMachine);
                store.Open(OpenFlags.ReadWrite);
                store.Add(persisted);
            }
            return persisted.Thumbprint;
        }

        // Signing writes into one shared staging directory, and two callers
        // can reach it at once: the DS3 monitor thread's auto-bind and the
        // pairing dialog's ceremony. The dialog suppresses the reader first,
        // but a monitor call already inside the bind keeps running, and
        // signing takes about a second. Unserialized, each run deletes the
        // other's catalog mid-sign.
        private static readonly object _signLock = new object();

        /// <summary>Generates and signs ds3_winusb.cat for the staged INF with
        /// this machine's certificate. ALWAYS regenerates: a catalog left in
        /// the staging directory by an earlier run is validly signed and still
        /// chains, so trusting its presence would skip regeneration after the
        /// INF changed and hand pnputil a package whose hashes no longer match
        /// it. That is the same shape as the shipped-catalog bug this replaced,
        /// one layer in.</summary>
        internal static bool SignWinUsbPackage(string dir, Action<string> log)
            => SignDriverPackage(dir, "ds3_winusb.cat", log);

        /// <summary>Generates and signs the catalog a staged INF names, with
        /// this machine's certificate. The DS3 package and every package
        /// VendorUsbDriverInstaller writes go through here, one at a time,
        /// under the one certificate.</summary>
        internal static bool SignDriverPackage(string dir, string catalogName, Action<string> log)
        {
            if (OffLimitsForTest)
            {
                log?.Invoke("Preparing the USB driver failed: the test host signs no driver package.");
                return false;
            }
            lock (_signLock)
            try
            {
                string thumb = EnsureSigningCertificate();

                foreach (string stale in Directory.GetFiles(dir, "*.cat"))
                    try { File.Delete(stale); } catch { }

                // The catalog is written for the machine doing the install,
                // not for the architecture this process was built for
                // (DriverPackageCatalog.OsAttribute).
                try { DriverPackageCatalog.Write(dir, RuntimeInformation.OSArchitecture); }
                catch (InvalidOperationException ex) { log("Catalog generation failed: " + ex.Message); return false; }

                string cat = Path.Combine(dir, catalogName);
                if (!File.Exists(cat)) { log($"Catalog generation produced no {catalogName}."); return false; }

                // By thumbprint, not by name: it names exactly the cert
                // EnsureSigningCertificate returned, on a machine that may
                // hold several code-signing certs.
                using (var certificate = SigningCertificate(thumb))
                {
                    if (certificate == null)
                    {
                        log("Catalog signing failed: this PC's certificate is not in its store with its key.");
                        return false;
                    }
                    try { DriverPackageCatalog.Sign(cat, certificate); }
                    catch (InvalidOperationException ex) { log("Catalog signing failed: " + ex.Message); return false; }
                }
                // Say so on SUCCESS too. This path's whole history is silent
                // failure, and a log that only speaks when something breaks
                // cannot distinguish "it worked" from "it never ran".
                log($"USB driver package signed with this PC's certificate ({thumb[..8]}).");
                return true;
            }
            catch (Exception ex) { log("Preparing the USB driver failed: " + ex.Message); return false; }
        }

        /// <summary>The thumbprint of the first certificate in
        /// <paramref name="found"/> that has its private key and stays good
        /// for more than 30 days after <paramref name="now"/>, or null. Every
        /// certificate a store hands out is a handle of its own, so each one
        /// in <paramref name="found"/> is closed here, the one picked
        /// too.</summary>
        internal static string UsableSigningThumbprint(X509Certificate2Collection found, DateTime now)
        {
            string thumbprint = null;
            foreach (var c in found)
            {
                if (thumbprint == null && c.NotAfter > now.AddDays(30) && c.HasPrivateKey)
                    thumbprint = c.Thumbprint;
                c.Dispose();
            }
            return thumbprint;
        }

        /// <summary>Closes every certificate in a collection a store handed
        /// out.</summary>
        private static void CloseAll(X509Certificate2Collection certificates)
        {
            foreach (var c in certificates) c.Dispose();
        }

        /// <summary>The certificate with this thumbprint from
        /// LocalMachine\My, with its private key, or null. The caller
        /// disposes it.</summary>
        private static X509Certificate2 SigningCertificate(string thumbprint)
        {
            using var my = new X509Store(StoreName.My, StoreLocation.LocalMachine);
            my.Open(OpenFlags.ReadOnly);
            X509Certificate2 found = null;
            // Every certificate the store hands out is a handle of its own,
            // so each one that is not kept is closed here.
            foreach (var c in my.Certificates)
            {
                if (found == null && c.HasPrivateKey
                    && string.Equals(c.Thumbprint, thumbprint, StringComparison.OrdinalIgnoreCase))
                    found = c;
                else c.Dispose();
            }
            return found;
        }

        /// <summary>Runs a program and returns its exit code plus merged
        /// output. Async-drain, because a synchronous ReadToEnd on one stream
        /// before WaitForExit deadlocks the moment the child fills the OTHER
        /// stream's 4 KB pipe buffer: the child blocks writing stderr while we
        /// wait for a stdout EOF that only arrives at exit. A timed-out child
        /// is killed rather than orphaned. Two minutes by default, longer
        /// for BthPS3's own uninstaller.</summary>
        private static (int Code, string Output) RunTool(string exe, string args, string workingDir, int timeoutMs = 120000)
        {
            if (OffLimitsForTest)
                throw new System.ComponentModel.Win32Exception(5, "The test host starts no process: " + exe);
            var psi = new System.Diagnostics.ProcessStartInfo(exe, args)
            {
                WorkingDirectory = workingDir,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            using var p = System.Diagnostics.Process.Start(psi);
            var sb = new System.Text.StringBuilder();
            p.OutputDataReceived += (_, e) => { if (e.Data != null) lock (sb) sb.AppendLine(e.Data); };
            p.ErrorDataReceived += (_, e) => { if (e.Data != null) lock (sb) sb.AppendLine(e.Data); };
            p.BeginOutputReadLine();
            p.BeginErrorReadLine();
            if (!p.WaitForExit(timeoutMs))
            {
                try { p.Kill(entireProcessTree: true); } catch { }
                lock (sb) return (-1, (sb + $"\n(timed out after {timeoutMs / 1000} s)").Trim());
            }
            // The overload with no timeout flushes the async readers, so the
            // buffer is complete before it is read.
            p.WaitForExit();
            lock (sb) return (p.ExitCode, sb.ToString().Trim());
        }

        /// <summary>True when the WinUSB package's catalog chains to a root
        /// this machine trusts. Windows refuses a package whose catalog does
        /// not, and the refusal surfaces as a generic install error, so an
        /// unchecked bind reports nothing a user can act on. Checked after
        /// signing as the proof the signing worked.</summary>
        public static bool IsWinUsbPackageTrusted(out string signer)
        {
            signer = null;
            try { return IsCatalogTrusted(Path.Combine(ExtractDrivers(), "WinUSB", "ds3_winusb.cat"), out signer); }
            catch { return false; }
        }

        /// <summary>As above for any catalog this machine signed.</summary>
        internal static bool IsCatalogTrusted(string cat, out string signer)
        {
            signer = null;
            try
            {
                if (!File.Exists(cat)) return false;
                // X509CertificateLoader, the SYSLIB0057 replacement, loads a
                // certificate FILE. Reading the signer out of a signed file
                // is what this needs and CreateFromSignedFile is still the
                // only managed API that does it. Both handles are disposed:
                // the inner one is its own X509Certificate, and this runs up
                // to twice per bind attempt.
#pragma warning disable SYSLIB0057
                using var signed = X509Certificate2.CreateFromSignedFile(cat);
#pragma warning restore SYSLIB0057
                using var cert = new X509Certificate2(signed);
                signer = cert.Subject;
                using var chain = new X509Chain();
                chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
                return chain.Build(cert);
            }
            catch { return false; }
        }

        /// <summary>Binds the docked DS3 to inbox WinUSB so its magic reports can be
        /// sent. No-op if the WinUSB interface is already present.</summary>
        public static bool EnsureWinUsbBound(Action<string> log, CancellationToken ct)
            => EnsureWinUsbBound(log, ct, Ds3PidToken, "DS3");

        /// <summary>As above for a named pad. The Navigation controller
        /// (PID_042F) takes the same ceremony as the DualShock 3 because it
        /// is a DS3 in a smaller shell: same 0xF2/0xF5 sixpair reports,
        /// equally absent from its HID descriptor. With
        /// <paramref name="automatic"/>, the bind a plugged-in pad gets on
        /// its own, a pad Windows' own WinUSB did not take earlier in this
        /// run is left alone. A Pair click tries it again.</summary>
        public static bool EnsureWinUsbBound(
            Action<string> log, CancellationToken ct, string pidToken, string padLabel, bool automatic = false)
        {
            if (OffLimitsForTest) return false;
            try
            {
                // The DOCKED PAD decides, never the interface registry. The
                // old fast path ("an interface with our GUID exists, so we
                // are bound") lied two ways at once (#285): the DS3 carries
                // no USB serial, so EVERY port is its own devnode, and a
                // registration living on a different node (a second pad
                // left charging, an old port) kept the GUID present while
                // the live pad sat on HidUsb. And the install below was
                // non-forced DiInstallDriver, which loses the driver
                // ranking contest to inbox WHQL HidUsb on machines with
                // strict signature ranking, since this package is
                // Authenticode-only by design. Both together produced the
                // reporter's state: pad on HidUsb forever, ceremony talking
                // to a stale interface within 3 ms and failing err=31.
                var nodes = ListSonyUsbNodes(pidToken);
                foreach (var n in nodes)
                    log($"{padLabel} USB node: {n.InstanceId} on {(n.Service.Length == 0 ? "(no driver)" : n.Service)}");
                if (nodes.Count == 0)
                {
                    log($"No USB {padLabel} node is present.");
                    _lastWinUsbFailure = null;
                    return false;
                }

                // Coexistence: a pad owned by a real third-party function
                // driver (DsHidMini's WUDFRd, ...) is never stolen, even by
                // the explicit ceremony. Inbox HidUsb, driverless, and
                // generic WINUSB states are ours to (re)bind.
                var foreign = nodes.Where(n => n.Service.Length != 0
                    && !n.Service.Equals("HidUsb", StringComparison.OrdinalIgnoreCase)
                    && !n.Service.Equals("WINUSB", StringComparison.OrdinalIgnoreCase)).ToList();
                if (foreign.Count > 0)
                {
                    log($"A {padLabel} is owned by another driver ({foreign[0].Service}); not rebinding it.");
                    _lastWinUsbFailure = null;
                    return false;
                }

                if (nodes.All(n => n.Service.Equals("WINUSB", StringComparison.OrdinalIgnoreCase))
                    && HasActiveWinUsbInterface(pidToken.ToLowerInvariant()))
                    return true;   // the live pad really is ours

                // This PC refused the package earlier in this run, and
                // nothing about that changes before PadForge restarts.
                if (s_packageRefused)
                    return BindInboxWinUsb(nodes, padLabel, automatic, log);

                string dir = ExtractDrivers();
                string winusb = Path.Combine(dir, "WinUSB");
                log("Preparing the controller over USB...");

                // Sign the package with this machine's own certificate before
                // installing it. No signed artifact ships, so this is not a
                // fallback: it is how the package comes to exist. Run
                // unconditionally rather than trusting a catalog an earlier
                // run left in the staging directory, which would still chain
                // happily while covering a previous version of the INF.
                if (!SignWinUsbPackage(winusb, log))
                {
                    _lastWinUsbFailure = "sign-failed";
                    return false;
                }
                if (!IsWinUsbPackageTrusted(out string signer))
                {
                    log($"WinUSB driver package is still untrusted (signer: {signer ?? "unknown"}); "
                        + $"Windows would refuse the install, so the {padLabel} stays on the inbox HID driver.");
                    _lastWinUsbFailure = "driver-untrusted";
                    return false;
                }
                _lastWinUsbFailure = null;
                string infPath = Path.Combine(winusb, "ds3_winusb.inf");
                InstallInf(infPath, log);

                // Bind the LIVE pad by force. DiInstallDriver above only
                // stocks the store and applies by ranking, and ranking
                // prefers inbox WHQL over an Authenticode package, so on a
                // strict-ranking machine it silently applies nothing. The
                // targeted forced update is the DsHidMini/ScpToolkit
                // pattern and is deterministic everywhere.
                // ONLY the pad this call is about. The package covers the
                // DualShock 3 and the Navigation controller, both of which
                // hide their 0xF2/0xF5 sixpair reports from the HID
                // descriptor and are unpairable until they sit on WinUSB.
                // Binding both here would drag whichever one is merely
                // plugged in off the inbox driver as a side effect of the
                // other one's ceremony, which would break its ordinary HID
                // input for no reason.
                string hwid = @"USB\VID_054C&" + pidToken;
                // The pad leaves and comes back on WinUSB: the connection
                // overlays wait for it to settle (#600 item 42).
                PadForge.Engine.OwnDrops.Settle();
                if (!UpdateDriverForPlugAndPlayDevices(IntPtr.Zero, hwid,
                        infPath, INSTALLFLAG_FORCE | INSTALLFLAG_NONINTERACTIVE, out _))
                {
                    int err = Marshal.GetLastWin32Error();
                    // ERROR_NO_SUCH_DEVINST: the pad vanished mid-ceremony.
                    // Anything else still gets the poll below, since the
                    // non-forced install may have landed on lenient-ranking
                    // machines. The signature refusal does not: no package
                    // was installed, and the pad goes to Windows' own WinUSB.
                    log($"Forced WinUSB bind for {hwid} returned err={err}.");
                    if (NotePackageInstallError(err))
                    {
                        log($"Windows refused PadForge's USB driver package on this PC; binding the {padLabel} "
                            + "to Windows' own WinUSB driver. The package is not offered again until PadForge restarts.");
                        return BindInboxWinUsb(nodes, padLabel, automatic, log);
                    }
                }

                return WaitForWinUsbBind(pidToken, padLabel, log, ct);
            }
            catch (Exception ex) { log("WinUSB bind failed: " + ex.Message); return false; }
        }

        /// <summary>Waits for a bind to land. The bind takes a moment to
        /// re-enumerate the USB node. Done means the LIVE node(s) report the
        /// WINUSB service and our interface is ACTIVE, not merely that a GUID
        /// is registered somewhere.</summary>
        private static bool WaitForWinUsbBind(string pidToken, string padLabel, Action<string> log, CancellationToken ct)
        {
            for (int i = 0; i < 20 && !ct.IsCancellationRequested; i++)
            {
                var now = ListSonyUsbNodes(pidToken);
                if (now.Count > 0
                    && now.All(n => n.Service.Equals("WINUSB", StringComparison.OrdinalIgnoreCase))
                    && HasActiveWinUsbInterface(pidToken.ToLowerInvariant()))
                {
                    log($"{padLabel} bound to WinUSB.");
                    return true;
                }
                Thread.Sleep(250);
            }
            // The pad this call is about, not the DualShock 3. Enumerating
            // that family here reported no DualShock 3 node for a Navigation
            // controller sitting on the cable, which is the wrong-pad
            // diagnostic the shared enumeration was added to end.
            var final = ListSonyUsbNodes(pidToken);
            log("WinUSB bind did not land: "
                + (final.Count == 0 ? $"no {padLabel} node present"
                    : string.Join(", ", final.Select(n => $"{n.InstanceId} on {(n.Service.Length == 0 ? "(no driver)" : n.Service)}"))));
            return false;
        }

        /// <summary><para>Binds the pad's live nodes to Windows' own WinUSB
        /// driver, on a PC that refused PadForge's package. Microsoft's
        /// procedure for a device with no INF of its own ("Installing WinUSB
        /// by specifying the system-provided device class", WinUSB
        /// Installation for Developers) picks "WinUsb Device" from
        /// winusb.inf by hand and then adds DeviceInterfaceGUIDs under the
        /// device's Device Parameters key, because that entry registers no
        /// interface. The same two steps by hand bound a device on Windows
        /// 11 ARM64 after a self-signed package was refused there (libwdi
        /// issue 289).</para>
        ///
        /// <para>The value goes in first, with the GUID PadForge's own
        /// package writes, so WinUSB registers the same interface when it
        /// loads and the reader, the SPINT_ACTIVE check and the device-change
        /// fingerprint all find the pad as before. A node whose value cannot
        /// be written is left on its driver: on WINUSB with no interface the
        /// pad would be unreachable and never offered a bind again.</para>
        ///
        /// <para>The driver goes on the way Nefarius.Utilities.DeviceManagement
        /// does it (PnPDevice.InstallNullDriver, then InstallCustomDriver):
        /// the null driver empties the node's setup class, so a class driver
        /// list built from winusb.inf alone lists its models. A node that
        /// takes the null driver and not WinUSB is uninstalled, so it comes
        /// back on its own driver.</para>
        ///
        /// <para>A cancel does not end it once it has begun. The waits are
        /// short, and only their end tells whether the pad is held from the
        /// auto-bind or not. <see cref="BindInboxPads"/> has the order, and
        /// what the answer means with several pads plugged in.</para></summary>
        private static bool BindInboxWinUsb(List<(string InstanceId, string Service)> nodes,
            string padLabel, bool automatic, Action<string> log)
        {
            _lastWinUsbFailure = "driver-untrusted";
            var service = nodes.ToDictionary(n => n.InstanceId, n => n.Service, StringComparer.OrdinalIgnoreCase);
            var guid = new Guid(Ds3InterfaceGuid);
            static bool OnWinUsb(string id)
                => string.Equals(VendorUsbDriverInstaller.ServiceOf(id), "WINUSB", StringComparison.OrdinalIgnoreCase);
            PadForge.Engine.OwnDrops.Settle();
            bool bound = BindInboxPads(nodes.Select(n => n.InstanceId).ToList(), automatic,
                id => BindNodeToInboxWinUsb(id, service[id], Ds3InterfaceGuid, log),
                id => OnWinUsb(id) && VendorUsbDriverInstaller.HasActiveInterface(id, guid),
                id =>
                {
                    // On WinUSB with no interface: the value is written again
                    // and the pad's port cycled, the "disconnect and
                    // reconnect to the same port" step of Microsoft's
                    // procedure, so WinUSB reads it as it loads.
                    if (!OnWinUsb(id) || !WriteInterfaceGuid(id, Ds3InterfaceGuid, out _)) return false;
                    try { PnPDevice.GetDeviceByInstanceId(id, DeviceLocationFlags.Normal).ToUsbPnPDevice().CyclePort(); }
                    catch (Exception ex) { log($"Could not cycle the port of {id}: {ex.Message}"); }
                    return true;
                },
                ids =>
                {
                    // On WinUSB with no interface neither SDL nor PadForge can
                    // read the pad, and the auto-bind never offers WINUSB a
                    // bind, so it goes back to its own driver.
                    foreach (string id in ids)
                    {
                        log($"WinUSB bind did not land on the {padLabel} {id}.");
                        if (!OnWinUsb(id)) continue;
                        try { PnPDevice.GetDeviceByInstanceId(id, DeviceLocationFlags.Normal).Uninstall(out _); }
                        catch (Exception ex) { log($"Could not return {id} to its own driver: {ex.Message}"); }
                    }
                    try { Devcon.Refresh(); } catch { }
                },
                Thread.Sleep);
            if (bound)
            {
                log($"{padLabel} bound to WinUSB.");
                _lastWinUsbFailure = null;
            }
            return bound;
        }

        /// <summary><para>The bind to Windows' own WinUSB over the plugged-in
        /// pads of one model. A pad that <paramref name="landed"/> says works
        /// already is not touched, and with <paramref name="automatic"/> one
        /// that failed earlier in this run is not either. Each other pad is
        /// bound by itself, so one that does not take the driver keeps no
        /// other from it.</para>
        ///
        /// <para>Only the pads that took the driver are waited for, up to
        /// 5 seconds, since Windows takes a moment to bring the interface up.
        /// Those still without it get <paramref name="cycle"/> and one more
        /// wait. The rest go back to their own driver
        /// (<paramref name="putBack"/>). Each pad that failed is held from
        /// the auto-bind, and each that landed is released.</para>
        ///
        /// <para>True when a pad of the model works on WinUSB now, whichever
        /// it is: that is the one the caller opens next.</para></summary>
        internal static bool BindInboxPads(IReadOnlyList<string> ids, bool automatic, Func<string, bool> bindNode,
            Func<string, bool> landed, Func<string, bool> cycle, Action<IReadOnlyList<string>> putBack, Action<int> sleep)
        {
            var working = ids.Where(landed).ToList();
            var tried = ids.Where(id => !working.Contains(id) && !(automatic && InboxBindHeld(id))).ToList();
            var taken = tried.Where(bindNode).ToList();
            var late = Late(taken);
            var cycled = late.Where(cycle).ToList();
            late = late.Except(cycled).Concat(Late(cycled)).ToList();
            if (late.Count > 0) putBack(late);
            taken = taken.Except(late).ToList();
            NoteInboxBind(taken, landed: true);
            NoteInboxBind(tried.Except(taken), landed: false);
            return working.Count + taken.Count > 0;

            // The pads that are still not up when the wait ends.
            List<string> Late(List<string> pads)
            {
                for (int i = 0; i < 20; i++)
                {
                    pads = pads.Where(id => !landed(id)).ToList();
                    if (pads.Count == 0) break;
                    sleep(250);
                }
                return pads;
            }
        }

        /// <summary>Puts one node on Windows' own WinUSB driver: the
        /// DeviceInterfaceGUIDs value first, with <paramref name="interfaceGuid"/>,
        /// then the null driver and winusb.inf's "WinUsb Device" entry
        /// (<see cref="InstallInboxWinUsb"/>). False when it did not take:
        /// a node whose value could not be written is left on its driver, and
        /// a node that took the null driver and not WinUSB is uninstalled and
        /// re-enumerated, so it comes back on its own driver. The DualShock 3
        /// bind and the vendor bind
        /// (<see cref="VendorUsbDriverInstaller.Bind"/>) both bind this way
        /// on a PC that refused PadForge's package.</summary>
        internal static bool BindNodeToInboxWinUsb(string instanceId, string service, string interfaceGuid, Action<string> log)
        {
            if (!WriteInterfaceGuid(instanceId, interfaceGuid, out int werr))
            {
                log($"Could not name the WinUSB interface of {instanceId} (err={werr}); it stays on "
                    + $"{(string.IsNullOrEmpty(service) ? "(no driver)" : service)}.");
                return false;
            }
            IPnPDevice dev = null;
            try
            {
                dev = PnPDevice.GetDeviceByInstanceId(instanceId, DeviceLocationFlags.Normal);
                dev.InstallNullDriver(out _);
                int ierr = InstallInboxWinUsb(instanceId, log);
                if (ierr == 0) return true;
                log($"Windows' own WinUSB driver did not install on {instanceId} (err={ierr}).");
            }
            catch (Exception ex) { log($"Windows' own WinUSB driver did not install on {instanceId}: {ex.Message}"); }
            try { dev?.Uninstall(out _); Devcon.Refresh(); } catch { }
            return false;
        }

        private const string Ds3InterfaceGuid = "{B35924D6-3E16-4A9E-9782-5524A4B79BAC}";

        /// <summary>True for a node PadForge bound to Windows' own WinUSB
        /// (<see cref="BindInboxWinUsb"/>): on the WINUSB service through
        /// winusb.inf itself, with PadForge's GUID in DeviceInterfaceGUIDs.
        /// A node on PadForge's package has an oem INF and goes with the
        /// package. A node on another program's driver (DsHidMini's WUDFRd)
        /// is not on WINUSB. <paramref name="ourGuid"/> is the GUID the bind
        /// wrote: the DualShock 3's unless the vendor bind asks with its
        /// own.</summary>
        internal static bool IsPadForgeInboxBinding(string service, string infPath, IEnumerable<string> interfaceGuids,
            string ourGuid = Ds3InterfaceGuid)
            => string.Equals(service, "WINUSB", StringComparison.OrdinalIgnoreCase)
               && string.Equals(Path.GetFileName(infPath ?? string.Empty), "winusb.inf", StringComparison.OrdinalIgnoreCase)
               && (interfaceGuids ?? Array.Empty<string>()).Any(g => string.Equals(g, ourGuid, StringComparison.OrdinalIgnoreCase));

        /// <summary>The DualShock 3 and Navigation nodes PadForge bound to
        /// Windows' own WinUSB, for the driver removal. Reads only.</summary>
        internal static List<string> ListInboxBindings()
        {
            var found = new List<string>();
            foreach (string pid in new[] { Ds3PidToken, NavPidToken })
            {
                foreach (var n in ListSonyUsbNodes(pid))
                {
                    try
                    {
                        if (!n.Service.Equals("WINUSB", StringComparison.OrdinalIgnoreCase)) continue;
                        var dev = PnPDevice.GetDeviceByInstanceId(n.InstanceId, DeviceLocationFlags.Normal);
                        string inf = dev.GetCurrentDriver().InfPath;
                        using var key = Registry.LocalMachine.OpenSubKey(
                            @"SYSTEM\CurrentControlSet\Enum\" + n.InstanceId + @"\Device Parameters");
                        if (IsPadForgeInboxBinding(n.Service, inf, key?.GetValue("DeviceInterfaceGUIDs") as string[]))
                            found.Add(n.InstanceId);
                    }
                    catch { }
                }
            }
            return found;
        }

        /// <summary>Puts a node PadForge bound to Windows' own WinUSB back
        /// on its own driver: the DeviceInterfaceGUIDs value PadForge wrote
        /// is deleted, then the node is uninstalled and re-enumerated, the
        /// way a failed inbox bind is undone.</summary>
        internal static void RestoreInboxBinding(string instanceId, Action<string> log)
        {
            if (OffLimitsForTest) throw new InvalidOperationException("The test host changes no driver.");
            IntPtr set = SetupDiCreateDeviceInfoList(IntPtr.Zero, IntPtr.Zero);
            if (set == new IntPtr(-1)) throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
            try
            {
                var dev = new SP_DEVINFO_DATA { cbSize = Marshal.SizeOf<SP_DEVINFO_DATA>() };
                if (!SetupDiOpenDeviceInfo(set, instanceId, IntPtr.Zero, 0, ref dev))
                    throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
                IntPtr hkey = SetupDiCreateDevRegKey(set, ref dev, DICS_FLAG_GLOBAL, 0, DIREG_DEV, IntPtr.Zero, IntPtr.Zero);
                if (hkey == new IntPtr(-1)) throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
                using (var key = RegistryKey.FromHandle(new Microsoft.Win32.SafeHandles.SafeRegistryHandle(hkey, true)))
                    key.DeleteValue("DeviceInterfaceGUIDs", throwOnMissingValue: false);
            }
            finally { SetupDiDestroyDeviceInfoList(set); }
            PadForge.Engine.OwnDrops.Settle();
            PnPDevice.GetDeviceByInstanceId(instanceId, DeviceLocationFlags.Normal).Uninstall(out _);
            Devcon.Refresh();
            log($"{instanceId} returned to its own driver.");
        }

        /// <summary>Writes DeviceInterfaceGUIDs (REG_MULTI_SZ) into the
        /// node's hardware key, Device Parameters, which SetupDiCreateDevRegKey
        /// opens for DIREG_DEV: the value ds3_winusb.inf's HW section writes
        /// with the DualShock 3's GUID, and the vendor package's with its
        /// own. libusb reads the same value from the same key
        /// (windows_winusb.c get_guid, SetupDiOpenDevRegKey DIREG_DEV).</summary>
        private static bool WriteInterfaceGuid(string instanceId, string interfaceGuid, out int err)
        {
            err = 0;
            if (OffLimitsForTest) { err = 5; return false; }
            IntPtr set = SetupDiCreateDeviceInfoList(IntPtr.Zero, IntPtr.Zero);
            if (set == new IntPtr(-1)) { err = Marshal.GetLastWin32Error(); return false; }
            try
            {
                var dev = new SP_DEVINFO_DATA { cbSize = Marshal.SizeOf<SP_DEVINFO_DATA>() };
                if (!SetupDiOpenDeviceInfo(set, instanceId, IntPtr.Zero, 0, ref dev))
                { err = Marshal.GetLastWin32Error(); return false; }
                IntPtr hkey = SetupDiCreateDevRegKey(set, ref dev, DICS_FLAG_GLOBAL, 0, DIREG_DEV, IntPtr.Zero, IntPtr.Zero);
                if (hkey == new IntPtr(-1)) { err = Marshal.GetLastWin32Error(); return false; }
                using var key = RegistryKey.FromHandle(new Microsoft.Win32.SafeHandles.SafeRegistryHandle(hkey, true));
                key.SetValue("DeviceInterfaceGUIDs", new[] { interfaceGuid }, RegistryValueKind.MultiString);
                return true;
            }
            catch (Exception ex) { err = ex.HResult; return false; }
            finally { SetupDiDestroyDeviceInfoList(set); }
        }

        /// <summary>Installs winusb.inf's "WinUsb Device" entry on a node
        /// that holds the null driver, and returns 0 or the error. The calls
        /// and their order are Nefarius.Utilities.DeviceManagement's
        /// PnPDevice.InstallCustomDriver and devcon's driver-list dump
        /// (DI_ENUMSINGLEINF with DriverPath, DI_FLAGSEX_ALLOWEXCLUDEDDRVS,
        /// a class driver list, SetupDiSetSelectedDriver, DiInstallDevice),
        /// with the entry picked by hardware ID
        /// (<see cref="PickInboxWinUsbDriver"/>).</summary>
        private static int InstallInboxWinUsb(string instanceId, Action<string> log)
        {
            if (OffLimitsForTest) return 5;
            IntPtr set = SetupDiCreateDeviceInfoList(IntPtr.Zero, IntPtr.Zero);
            if (set == new IntPtr(-1)) return Marshal.GetLastWin32Error();
            var dev = new SP_DEVINFO_DATA { cbSize = Marshal.SizeOf<SP_DEVINFO_DATA>() };
            bool listBuilt = false;
            try
            {
                if (!SetupDiOpenDeviceInfo(set, instanceId, IntPtr.Zero, 0, ref dev)) return Marshal.GetLastWin32Error();
                if (!SetupDiSetSelectedDevice(set, ref dev)) return Marshal.GetLastWin32Error();
                var p = new SP_DEVINSTALL_PARAMS { cbSize = Marshal.SizeOf<SP_DEVINSTALL_PARAMS>() };
                if (!SetupDiGetDeviceInstallParams(set, ref dev, ref p)) return Marshal.GetLastWin32Error();
                p.Flags |= DI_ENUMSINGLEINF;
                p.FlagsEx |= DI_FLAGSEX_ALLOWEXCLUDEDDRVS;
                p.DriverPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "INF", "winusb.inf");
                if (!SetupDiSetDeviceInstallParams(set, ref dev, ref p)) return Marshal.GetLastWin32Error();
                if (!SetupDiBuildDriverInfoList(set, ref dev, SPDIT_CLASSDRIVER)) return Marshal.GetLastWin32Error();
                listBuilt = true;

                var ids = new List<string>();
                var drv = new SP_DRVINFO_DATA { cbSize = Marshal.SizeOf<SP_DRVINFO_DATA>() };
                for (int i = 0; SetupDiEnumDriverInfo(set, ref dev, SPDIT_CLASSDRIVER, i, ref drv); i++)
                    ids.Add(DriverHardwareId(set, ref dev, ref drv));
                int pick = PickInboxWinUsbDriver(ids);
                if (pick < 0)
                {
                    log($"winusb.inf listed no WinUsb Device entry, only: {string.Join(", ", ids.Select(i => i ?? "(none)"))}");
                    return ERROR_NOT_FOUND;
                }
                if (!SetupDiEnumDriverInfo(set, ref dev, SPDIT_CLASSDRIVER, pick, ref drv)) return Marshal.GetLastWin32Error();
                if (!SetupDiSetSelectedDriver(set, ref dev, ref drv)) return Marshal.GetLastWin32Error();
                if (!DiInstallDevice(IntPtr.Zero, set, ref dev, ref drv, DIIDFLAG_NOFINISHINSTALLUI, out _)) return Marshal.GetLastWin32Error();
                return 0;
            }
            finally
            {
                if (listBuilt) SetupDiDestroyDriverInfoList(set, ref dev, SPDIT_CLASSDRIVER);
                SetupDiDestroyDeviceInfoList(set);
            }
        }

        /// <summary>The hardware ID of one driver list entry, the first
        /// string of SP_DRVINFO_DETAIL_DATA's HardwareID, or null.</summary>
        private static string DriverHardwareId(IntPtr set, ref SP_DEVINFO_DATA dev, ref SP_DRVINFO_DATA drv)
        {
            int size = Marshal.SizeOf<SP_DRVINFO_DETAIL_DATA>();
            SetupDiGetDriverInfoDetail(set, ref dev, ref drv, IntPtr.Zero, 0, out int need);
            int len = Math.Max(size, need);
            IntPtr buf = Marshal.AllocHGlobal(len);
            try
            {
                Marshal.WriteInt32(buf, size);
                if (!SetupDiGetDriverInfoDetail(set, ref dev, ref drv, buf, len, out _)) return null;
                return Marshal.PtrToStringUni(buf + (int)Marshal.OffsetOf<SP_DRVINFO_DETAIL_DATA>(nameof(SP_DRVINFO_DETAIL_DATA.HardwareID)));
            }
            finally { Marshal.FreeHGlobal(buf); }
        }

        /// <summary>Present USB DS3 nodes with their bound service, the
        /// ground truth EnsureWinUsbBound decides on.</summary>
        internal static List<(string InstanceId, string Service)> ListDs3UsbNodes()
            => ListSonyUsbNodes(Ds3PidToken);

        /// <summary>The USB nodes of one pad the WinUSB package covers.
        /// The DualShock 3 and the Navigation controller both need it: their
        /// sixpair reports are absent from the HID descriptor, so neither is
        /// pairable on the inbox driver. Asking for the wrong pad is how the
        /// Navigation ceremony reported "No USB DS3 node is present" with a
        /// Navigation controller plugged in.</summary>
        internal static List<(string InstanceId, string Service)> ListSonyUsbNodes(string pidToken)
        {
            var result = new List<(string, string)>();
            foreach (var id in FindSonyUsbNodes(pidToken))
            {
                try
                {
                    var dev = PnPDevice.GetDeviceByInstanceId(id, DeviceLocationFlags.Normal);
                    result.Add((id, dev.GetProperty<string>(DevicePropertyKey.Device_Service) ?? string.Empty));
                }
                catch { }
            }
            return result;
        }

        /// <summary>True when our DS3 WinUSB interface GUID has an ACTIVE
        /// registration (SPINT_ACTIVE), meaning a live winusb.sys stack is
        /// serving it right now. Registration alone persists in the
        /// registry across driver changes and proves nothing (#285).</summary>
        internal static bool HasActiveDs3WinUsbInterface()
            => HasActiveWinUsbInterface("pid_0268");

        /// <summary>As above for one named pad. The DS3 and the Navigation
        /// controller share the interface GUID, so an unfiltered check let
        /// one pad's live interface report the OTHER pad's bind as
        /// finished.</summary>
        internal static bool HasActiveWinUsbInterface(string pidPathToken)
        {
            var guid = new Guid("B35924D6-3E16-4A9E-9782-5524A4B79BAC");
            IntPtr set = SetupDiGetClassDevs(ref guid, IntPtr.Zero, IntPtr.Zero,
                DIGCF_PRESENT | DIGCF_DEVICEINTERFACE);
            if (set == IntPtr.Zero || set == new IntPtr(-1)) return false;
            try
            {
                var did = new SP_DEVICE_INTERFACE_DATA
                { cbSize = Marshal.SizeOf<SP_DEVICE_INTERFACE_DATA>() };
                for (int i = 0; SetupDiEnumDeviceInterfaces(set, IntPtr.Zero, ref guid, i, ref did); i++)
                {
                    if ((did.Flags & SPINT_ACTIVE) == 0) continue;
                    int req = 0;
                    SetupDiGetDeviceInterfaceDetail(set, ref did, IntPtr.Zero, 0, ref req, IntPtr.Zero);
                    IntPtr det = Marshal.AllocHGlobal(req);
                    try
                    {
                        Marshal.WriteInt32(det, IntPtr.Size == 8 ? 8 : 6);
                        if (SetupDiGetDeviceInterfaceDetail(set, ref did, det, req, ref req, IntPtr.Zero))
                        {
                            string p = Marshal.PtrToStringUni(det + 4);
                            if (p != null && p.IndexOf(pidPathToken,
                                    StringComparison.OrdinalIgnoreCase) >= 0)
                                return true;
                        }
                    }
                    finally { Marshal.FreeHGlobal(det); }
                }
                return false;
            }
            finally { SetupDiDestroyDeviceInfoList(set); }
        }

        /// <summary>Silent form of <see cref="LogBthPs3ChildState"/> for the
        /// post-ceremony watcher: same read-only enumeration, no logging, so a
        /// poll loop can call it every few seconds without flooding the DIAG
        /// ring. Returns false only when the probe itself failed.</summary>
        internal static bool TryProbeBthPs3Children(out int children, out bool activeIface, out string detail)
        {
            children = 0; activeIface = false; detail = "";
            try
            {
                var rawIf = new Guid("968E1849-73B1-4876-B80A-ED6DD171489B");
                IntPtr ifSet = SetupDiGetClassDevs(ref rawIf, IntPtr.Zero, IntPtr.Zero,
                    DIGCF_PRESENT | DIGCF_DEVICEINTERFACE);
                if (ifSet != IntPtr.Zero && ifSet != new IntPtr(-1))
                {
                    try
                    {
                        var did = new SP_DEVICE_INTERFACE_DATA
                        { cbSize = Marshal.SizeOf<SP_DEVICE_INTERFACE_DATA>() };
                        for (int i = 0; SetupDiEnumDeviceInterfaces(ifSet, IntPtr.Zero, ref rawIf, i, ref did); i++)
                            if ((did.Flags & SPINT_ACTIVE) != 0) { activeIface = true; break; }
                    }
                    finally { SetupDiDestroyDeviceInfoList(ifSet); }
                }

                var sb = new System.Text.StringBuilder();
                Guid none = Guid.Empty;
                IntPtr set = SetupDiGetClassDevsEnum(ref none, "BTHPS3BUS", IntPtr.Zero,
                    DIGCF_PRESENT | DIGCF_ALLCLASSES);
                if (set != IntPtr.Zero && set != new IntPtr(-1))
                {
                    try
                    {
                        var dev = new SP_DEVINFO_DATA { cbSize = Marshal.SizeOf<SP_DEVINFO_DATA>() };
                        for (int i = 0; SetupDiEnumDeviceInfo(set, i, ref dev); i++)
                        {
                            children++;
                            uint status = 0, problem = 0;
                            int cr = CM_Get_DevNode_Status(out status, out problem, dev.DevInst, 0);
                            sb.Append(sb.Length > 0 ? ", " : "")
                              .Append(cr == 0 ? $"problem={problem}" : $"status-query-failed(cr={cr})");
                        }
                    }
                    finally { SetupDiDestroyDeviceInfoList(set); }
                }
                detail = sb.ToString();
                return true;
            }
            catch { return false; }
        }

        private const uint IOCTL_BTHPS3PSM_GET_PSM_PATCHING = 0x2A6C0C;
        private const uint SPDRP_HARDWAREID = 0x01;

        [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool SetupDiGetDeviceRegistryProperty(
            IntPtr set, ref SP_DEVINFO_DATA dev, uint prop, out uint regType,
            byte[] buffer, uint size, out uint required);

        /// <summary>REG_MULTI_SZ-safe string property read: the embedded nulls
        /// between hardware ids become spaces so a substring match sees every
        /// entry.</summary>
        private static string GetDeviceStringProperty(IntPtr set, ref SP_DEVINFO_DATA dev, uint prop)
        {
            SetupDiGetDeviceRegistryProperty(set, ref dev, prop, out _, null, 0, out uint needed);
            if (needed == 0 || needed > 8192) return null;
            var buffer = new byte[needed];
            if (!SetupDiGetDeviceRegistryProperty(set, ref dev, prop, out _, buffer, needed, out _)) return null;
            return System.Text.Encoding.Unicode.GetString(buffer).Replace('\0', ' ').Trim();
        }

        /// <summary>Reads the LIVE armed state of every BthPS3PSM filter
        /// instance via the GET ioctl (contract pinned by
        /// BthPs3PsmIoctlTests: 408-byte struct, IsEnabled at offset 4).
        /// Returns false when the control device is unreachable or any radio
        /// query is incomplete. The
        /// post-ceremony watcher uses this to catch a filter that lost its
        /// arming between the ceremony and the PS press, which the toggle
        /// sweep's count alone cannot see.</summary>
        internal static bool TryGetPsmPatchState(out int radios, out int armed)
        {
            var snapshot = ReadPsmPatchSnapshot();
            radios = snapshot.Radios.Count;
            armed = snapshot.ArmedCount;
            return snapshot.Complete;
        }

        internal static PsmPatchSnapshot ReadPsmPatchSnapshot()
        {
            IntPtr h = CreateFile(PsmControlPath, GENERIC_READ | GENERIC_WRITE, FILE_SHARE_RW,
                IntPtr.Zero, OPEN_EXISTING, FILE_FLAG_NO_BUFFERING | FILE_FLAG_WRITE_THROUGH, IntPtr.Zero);
            if (h == INVALID_HANDLE) return PsmPatchSnapshot.Unavailable(Marshal.GetLastWin32Error());
            try
            {
                return PsmPatchSnapshot.Read(buffer =>
                {
                    bool success = DeviceIoControl(h, IOCTL_BTHPS3PSM_GET_PSM_PATCHING,
                        buffer, buffer.Length, buffer, buffer.Length, out int returned, IntPtr.Zero);
                    return new PsmQueryResult(success, returned, success ? 0 : Marshal.GetLastWin32Error());
                });
            }
            catch { return PsmPatchSnapshot.Unavailable(PsmPatchSnapshot.InvalidData); }
            finally { CloseHandle(h); }
        }

        /// <summary>True while a Wii pairing scan holds PSM patching off. Its
        /// end reconciles the policy, so nothing else turns patching back on
        /// meanwhile.</summary>
        internal static bool PsmEnablingSuspended => PsmCoordinator.IsSuspended;

        /// <summary>Starts the grace after BthPS3 refused a pad outside the
        /// PlayStation 3 family (#602): patching off on every filter instance,
        /// through the coordinator. BthPS3 itself turns off instance 0 only
        /// (L2CAP.Connect.c:235-238), and a radio restart can leave an older
        /// instance listed ahead of the live one (2026-12-01: two instances for
        /// one radio, both reporting its link), so only a sweep of every index
        /// reaches the instance that rewrites the retry. False when a grace
        /// already runs or a Wii scan holds patching off.</summary>
        internal static bool BeginPsmRefusalGrace(Action<string> log)
        {
            var messages = new System.Collections.Generic.List<string>();
            bool began = PsmCoordinator.BeginRefusalGrace(() => SetPsmPatchingCore(false, messages.Add, 0));
            foreach (string message in messages) log?.Invoke(message);
            return began;
        }

        /// <summary>Ends the grace, so the next refusal is answered again.</summary>
        internal static void EndPsmRefusalGrace() => PsmCoordinator.EndRefusalGrace();

        /// <summary>The device keys, under HKLM, of the Bluetooth radios the PSM
        /// filter keeps its patch state in: each present Bluetooth-class
        /// devnode whose Device Parameters key holds
        /// <see cref="PsmAutoDisableWatch.PatchValue"/>. The filter reads the
        /// value when it attaches and writes it on every change
        /// (BthPS3PSM Device.c:255, Sideband.c:614). Read-only.</summary>
        internal static System.Collections.Generic.List<string> PsmRadioKeyPaths()
        {
            var paths = new System.Collections.Generic.List<string>();
            Guid cls = BluetoothClass;
            IntPtr set = SetupDiGetClassDevs(ref cls, IntPtr.Zero, IntPtr.Zero, DIGCF_PRESENT);
            if (set == IntPtr.Zero || set == new IntPtr(-1)) return paths;
            try
            {
                var dev = new SP_DEVINFO_DATA { cbSize = Marshal.SizeOf<SP_DEVINFO_DATA>() };
                var id = new System.Text.StringBuilder(512);
                for (int i = 0; SetupDiEnumDeviceInfo(set, i, ref dev); i++)
                {
                    id.Clear();
                    if (!SetupDiGetDeviceInstanceId(set, ref dev, id, id.Capacity, out _)) continue;
                    string path = @"SYSTEM\CurrentControlSet\Enum\" + id + @"\Device Parameters";
                    try
                    {
                        using var key = Registry.LocalMachine.OpenSubKey(path);
                        if (key?.GetValue(PsmAutoDisableWatch.PatchValue) != null) paths.Add(path);
                    }
                    catch { /* a radio whose key cannot be read is not watched */ }
                }
            }
            finally { SetupDiDestroyDeviceInfoList(set); }
            return paths;
        }

        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool SetupDiGetDeviceInstanceId(IntPtr set, ref SP_DEVINFO_DATA data,
            System.Text.StringBuilder id, int size, out int required);

        /// <summary>True when an INBOX Bluetooth HID child for a DS3 is
        /// present (BTHENUM hardware id carrying VID&amp;0002054C_PID&amp;0268).
        /// Its appearance right after a PS press is the smoking gun for a
        /// disarmed PSM filter: the pad's connection ARRIVED at the radio but
        /// was not patched to BthPS3, so the inbox HID stack claimed it.</summary>
        internal static bool TryProbeInboxDs3HidChild(out string foundId)
        {
            foundId = null;
            try
            {
                Guid none = Guid.Empty;
                IntPtr set = SetupDiGetClassDevsEnum(ref none, "BTHENUM", IntPtr.Zero,
                    DIGCF_PRESENT | DIGCF_ALLCLASSES);
                if (set == IntPtr.Zero || set == new IntPtr(-1)) return false;
                try
                {
                    var dev = new SP_DEVINFO_DATA { cbSize = Marshal.SizeOf<SP_DEVINFO_DATA>() };
                    for (int i = 0; SetupDiEnumDeviceInfo(set, i, ref dev); i++)
                    {
                        string hwid = GetDeviceStringProperty(set, ref dev, SPDRP_HARDWAREID);
                        if (hwid != null
                            && hwid.IndexOf("VID&0002054C", StringComparison.OrdinalIgnoreCase) >= 0
                            && hwid.IndexOf("PID&0268", StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            foundId = hwid;
                            return true;
                        }
                    }
                }
                finally { SetupDiDestroyDeviceInfoList(set); }
                return true;
            }
            catch { return false; }
        }

        /// <summary>True when bthport has a device record for the pad's MAC
        /// (BTHPORT\Parameters\Devices\&lt;mac&gt;). The record appearing
        /// during the post-ceremony window proves the pad's page REACHED the
        /// radio, splitting radio-level silence from profile-level denial.</summary>
        internal static bool BthportDeviceRecordExists(string ds3Mac)
        {
            try
            {
                if (string.IsNullOrEmpty(ds3Mac)) return false;
                string key = ds3Mac.Replace(":", "").Replace("-", "").ToLowerInvariant();
                using var devices = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(
                    @"SYSTEM\CurrentControlSet\Services\BTHPORT\Parameters\Devices\" + key);
                return devices != null;
            }
            catch { return false; }
        }

        /// <summary>Answers the question the install gate cannot: is BthPS3.sys
        /// actually BOUND to the radio's live local-service PDO? The service key
        /// existing (IsServiceInstalled) held true for nine days on a machine
        /// where the present BTHENUM service node had NO driver bound, so the
        /// L2CAP server never registered, the radio dropped every page, and the
        /// 90 s watcher blamed the radio (#285). A reinstall that rebound the
        /// node fixed it within one pairing. Probe the binding, not the key.
        /// Returns: 1 bound, 0 present-but-unbound, -1 no present node.</summary>
        internal static int ProbeBthPs3ServiceBinding(out string detail)
        {
            detail = "no BTHENUM service node present";
            try
            {
                const string serviceClassId = "1CB831EA-79CD-4508-B0FC-85F7C85AE8E0";
                Guid none = Guid.Empty;
                IntPtr set = SetupDiGetClassDevsEnum(ref none, "BTHENUM", IntPtr.Zero,
                    DIGCF_PRESENT | DIGCF_ALLCLASSES);
                if (set == IntPtr.Zero || set == new IntPtr(-1))
                {
                    // Enumeration FAILED; without this the -1 shipped the
                    // init text "no BTHENUM service node present", reporting
                    // an API failure as node absence.
                    detail = "probe failed: SetupDiGetClassDevs error "
                        + System.Runtime.InteropServices.Marshal.GetLastWin32Error();
                    return -1;
                }
                try
                {
                    int found = -1;
                    var dev = new SP_DEVINFO_DATA { cbSize = Marshal.SizeOf<SP_DEVINFO_DATA>() };
                    for (int i = 0; SetupDiEnumDeviceInfo(set, i, ref dev); i++)
                    {
                        string hwid = GetDeviceStringProperty(set, ref dev, SPDRP_HARDWAREID);
                        if (hwid == null
                            || hwid.IndexOf(serviceClassId, StringComparison.OrdinalIgnoreCase) < 0)
                            continue;
                        string svc = GetDeviceStringProperty(set, ref dev, SPDRP_SERVICE);
                        bool bound = string.Equals(svc, "BthPS3", StringComparison.OrdinalIgnoreCase);
                        detail = $"service node present, svc={(string.IsNullOrEmpty(svc) ? "<none>" : svc)}";
                        if (bound) return 1;
                        found = 0;   // keep scanning: a later instance may be the bound one
                    }
                    return found;
                }
                finally { SetupDiDestroyDeviceInfoList(set); }
            }
            catch (Exception ex) { detail = "probe failed: " + ex.Message; return -1; }
        }

        private const uint SPDRP_SERVICE = 0x04;

        /// <summary>Removes BthPS3 bus children that cannot start because
        /// their devnode kept a configuration from an uninstalled function
        /// driver. The shape (#285, ScottVordem 2026-08-17): DsHidMini owned
        /// the child, DsHidMini was uninstalled, and the devnode's stale
        /// driver config now defeats the raw-PDO mode PadForge configures.
        /// A devnode with a configured driver is never started raw, so the
        /// child sits at CM problem 19 (registry configuration incomplete
        /// or damaged) or 28 (drivers not installed) forever. Removing the
        /// devnode is safe and self-healing: BthPS3 re-creates it fresh on
        /// the pad's next page, and fresh means raw. Only called when
        /// DsHidMini is absent, and only touches children that cannot
        /// start; a healthy or driver-bound child is never removed.
        /// Returns the number removed.</summary>
        internal static int RemoveStaleBthPs3Children(Action<string> log)
        {
            if (OffLimitsForTest) return 0;
            int removed = 0;
            try
            {
                if (IsDsHidMiniInstalled()) return 0;
                Guid none = Guid.Empty;
                IntPtr set = SetupDiGetClassDevsEnum(ref none, "BTHPS3BUS", IntPtr.Zero,
                    DIGCF_PRESENT | DIGCF_ALLCLASSES);
                if (set == IntPtr.Zero || set == new IntPtr(-1)) return 0;
                try
                {
                    var dev = new SP_DEVINFO_DATA { cbSize = Marshal.SizeOf<SP_DEVINFO_DATA>() };
                    for (int i = 0; SetupDiEnumDeviceInfo(set, i, ref dev); i++)
                    {
                        if (CM_Get_DevNode_Status(out _, out uint problem, dev.DevInst, 0) != 0)
                            continue;
                        if (problem != 19 && problem != 28) continue;
                        var rp = new SP_REMOVEDEVICE_PARAMS
                        {
                            ClassInstallHeader = new SP_CLASSINSTALL_HEADER
                            {
                                cbSize = Marshal.SizeOf<SP_CLASSINSTALL_HEADER>(),
                                InstallFunction = DIF_REMOVE,
                            },
                            Scope = DI_REMOVEDEVICE_GLOBAL,
                            HwProfile = 0,
                        };
                        if (SetupDiSetClassInstallParams(set, ref dev, ref rp, Marshal.SizeOf<SP_REMOVEDEVICE_PARAMS>())
                            && SetupDiCallClassInstaller(DIF_REMOVE, set, ref dev))
                        {
                            removed++;
                            log?.Invoke($"DS3PAIR removed stale BthPS3 child (problem={problem}).");
                        }
                        else
                        {
                            log?.Invoke($"DS3PAIR stale BthPS3 child removal FAILED (problem={problem}, err={Marshal.GetLastWin32Error()}).");
                        }
                    }
                }
                finally { SetupDiDestroyDeviceInfoList(set); }
            }
            catch (Exception ex) { log?.Invoke("DS3PAIR stale-child removal error: " + ex.Message); }
            return removed;
        }

        /// <summary>Reports what BthPS3 did with the pad's inbound
        /// connection, for the one failure this arc cannot currently tell
        /// apart from the log: the ceremony reports full success, the pad
        /// then flashes forever, and nothing downstream says why.
        ///
        /// <para>Three states, three different causes, and they are
        /// distinguishable only here. NO CHILD at all means the L2CAP
        /// connection never reached BthPS3, so the PSM patch or the radio
        /// is the suspect. A child with a PROBLEM CODE means BthPS3 built
        /// it and PnP could not start it: problem 28 (FAILED_INSTALL) is
        /// the RawPDO=0 case this file's step-7 comment describes, where
        /// the child wants a function driver no INF matches, which is
        /// exactly the "pad flashes forever" signature. A child with NO
        /// raw interface means it started but published nothing the reader
        /// can open.</para>
        ///
        /// <para>Read-only and best-effort: it never changes state and any
        /// failure degrades to a log line, because its whole job is to
        /// make a silent state speak.</para></summary>
        internal static void LogBthPs3ChildState(Action<string> log)
        {
            try
            {
                // The raw PDO's interface (GUID_DEVINTERFACE_BTHPS3). An
                // ACTIVE registration is the reader's open target, so it
                // is the success state.
                var rawIf = new Guid("968E1849-73B1-4876-B80A-ED6DD171489B");
                bool activeIface = false;
                IntPtr ifSet = SetupDiGetClassDevs(ref rawIf, IntPtr.Zero, IntPtr.Zero,
                    DIGCF_PRESENT | DIGCF_DEVICEINTERFACE);
                if (ifSet != IntPtr.Zero && ifSet != new IntPtr(-1))
                {
                    try
                    {
                        var did = new SP_DEVICE_INTERFACE_DATA
                        { cbSize = Marshal.SizeOf<SP_DEVICE_INTERFACE_DATA>() };
                        for (int i = 0; SetupDiEnumDeviceInterfaces(ifSet, IntPtr.Zero, ref rawIf, i, ref did); i++)
                            if ((did.Flags & SPINT_ACTIVE) != 0) { activeIface = true; break; }
                    }
                    finally { SetupDiDestroyDeviceInfoList(ifSet); }
                }

                // Every present devnode whose instance id is a BthPS3 bus
                // child, with its PnP problem code.
                int children = 0;
                var sb = new System.Text.StringBuilder();
                Guid none = Guid.Empty;
                IntPtr set = SetupDiGetClassDevsEnum(ref none, "BTHPS3BUS", IntPtr.Zero,
                    DIGCF_PRESENT | DIGCF_ALLCLASSES);
                if (set != IntPtr.Zero && set != new IntPtr(-1))
                {
                    try
                    {
                        var dev = new SP_DEVINFO_DATA { cbSize = Marshal.SizeOf<SP_DEVINFO_DATA>() };
                        for (int i = 0; SetupDiEnumDeviceInfo(set, i, ref dev); i++)
                        {
                            children++;
                            uint status = 0, problem = 0;
                            int cr = CM_Get_DevNode_Status(out status, out problem, dev.DevInst, 0);
                            sb.Append(sb.Length > 0 ? ", " : "")
                              .Append(cr == 0 ? $"problem={problem}" : $"status-query-failed(cr={cr})");
                        }
                    }
                    finally { SetupDiDestroyDeviceInfoList(set); }
                }

                // State only, no verdict. This probe is called as a BASELINE the
                // instant the ceremony hands off, before the user has unplugged
                // the pad or pressed PS, where zero children is the EXPECTED
                // reading. The old text appended "(the pad's connection did not
                // reach BthPS3)", which a reporter read as the failure verdict
                // and quoted back as the diagnosis (#285, 2026-08-15). The
                // causal claim belongs to the 90 s watcher, which has waited
                // long enough to earn it.
                log(children == 0
                    ? "BthPS3 child: NONE present."
                    : $"BthPS3 child: {children} present [{sb}], raw interface active={activeIface}.");
            }
            catch (Exception ex) { log("BthPS3 child probe failed: " + ex.Message); }
        }

        private const int SPINT_ACTIVE = 0x1;
        private const int DIGCF_PRESENT = 0x2;
        private const int DIGCF_ALLCLASSES = 0x4;
        private const int DIGCF_DEVICEINTERFACE = 0x10;
        private const uint INSTALLFLAG_FORCE = 0x1;
        private const uint INSTALLFLAG_NONINTERACTIVE = 0x4;

        [StructLayout(LayoutKind.Sequential)]
        private struct SP_DEVICE_INTERFACE_DATA
        {
            public int cbSize;
            public Guid InterfaceClassGuid;
            public int Flags;
            public IntPtr Reserved;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct SP_DEVINFO_DATA
        {
            public int cbSize;
            public Guid ClassGuid;
            public uint DevInst;
            public IntPtr Reserved;
        }

        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr SetupDiGetClassDevs(ref Guid g, IntPtr e, IntPtr w, int f);
        // Enumerator overload: the second parameter is the PnP enumerator
        // string ("BTHPS3BUS"), which the interface-GUID overload above
        // passes as IntPtr.Zero.
        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "SetupDiGetClassDevsW")]
        private static extern IntPtr SetupDiGetClassDevsEnum(ref Guid g, string enumerator, IntPtr w, int f);
        [DllImport("setupapi.dll", SetLastError = true)]
        private static extern bool SetupDiEnumDeviceInfo(IntPtr s, int i, ref SP_DEVINFO_DATA data);
        // The interface DETAIL is what carries the device path, and the path
        // is the only thing that says WHICH pad an interface belongs to now
        // that the DS3 and the Navigation controller share a GUID.
        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool SetupDiGetDeviceInterfaceDetail(
            IntPtr s, ref SP_DEVICE_INTERFACE_DATA d, IntPtr det, int ds, ref int req, IntPtr di);
        [DllImport("cfgmgr32.dll")]
        private static extern int CM_Get_DevNode_Status(out uint status, out uint problem, uint devInst, int flags);

        // Devnode removal, per DsHidMini's own ControlApp wrapper
        // (SetupApiWrapper.cs: DIF_REMOVE = 0x0005,
        // DI_REMOVEDEVICE_GLOBAL = 0x0001, same struct shapes).
        private const int DIF_REMOVE = 0x0005;
        private const int DI_REMOVEDEVICE_GLOBAL = 0x0001;

        [StructLayout(LayoutKind.Sequential)]
        private struct SP_CLASSINSTALL_HEADER
        {
            public int cbSize;
            public int InstallFunction;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct SP_REMOVEDEVICE_PARAMS
        {
            public SP_CLASSINSTALL_HEADER ClassInstallHeader;
            public int Scope;
            public int HwProfile;
        }

        [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Auto)]
        private static extern bool SetupDiSetClassInstallParams(IntPtr set,
            ref SP_DEVINFO_DATA dev, ref SP_REMOVEDEVICE_PARAMS p, int size);

        [DllImport("setupapi.dll", SetLastError = true)]
        private static extern bool SetupDiCallClassInstaller(int installFunction,
            IntPtr set, ref SP_DEVINFO_DATA dev);
        [DllImport("setupapi.dll", SetLastError = true)]
        private static extern bool SetupDiEnumDeviceInterfaces(IntPtr s, IntPtr d, ref Guid g, int i, ref SP_DEVICE_INTERFACE_DATA data);
        [DllImport("setupapi.dll")]
        private static extern bool SetupDiDestroyDeviceInfoList(IntPtr s);
        [DllImport("newdev.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool UpdateDriverForPlugAndPlayDevices(
            IntPtr hwndParent, string hardwareId, string fullInfPath, uint installFlags, out bool rebootRequired);

        // Windows' own WinUSB on a node, for a PC that refuses PadForge's
        // package (BindInboxWinUsb). Values from SetupAPI.h, struct shapes
        // as Nefarius.Utilities.DeviceManagement's SetupApi.cs declares them.
        private const int DI_ENUMSINGLEINF = 0x00010000;
        private const int DI_FLAGSEX_ALLOWEXCLUDEDDRVS = 0x00000800;
        private const int SPDIT_CLASSDRIVER = 0x1;
        private const int DICS_FLAG_GLOBAL = 0x1;
        private const int DIREG_DEV = 0x1;
        private const int ERROR_NOT_FOUND = 1168;
        private const int DIIDFLAG_NOFINISHINSTALLUI = 0x2;

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct SP_DEVINSTALL_PARAMS
        {
            public int cbSize;
            public int Flags;
            public int FlagsEx;
            public IntPtr hwndParent;
            public IntPtr InstallMsgHandler;
            public IntPtr InstallMsgHandlerContext;
            public IntPtr FileQueue;
            public IntPtr ClassInstallReserved;
            public uint Reserved;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
            public string DriverPath;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct SP_DRVINFO_DATA
        {
            public int cbSize;
            public uint DriverType;
            public IntPtr Reserved;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
            public string Description;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
            public string MfgName;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
            public string ProviderName;
            public System.Runtime.InteropServices.ComTypes.FILETIME DriverDate;
            public ulong DriverVersion;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct SP_DRVINFO_DETAIL_DATA
        {
            public int cbSize;
            public System.Runtime.InteropServices.ComTypes.FILETIME InfDate;
            public uint CompatIDsOffset;
            public uint CompatIDsLength;
            public IntPtr Reserved;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
            public string SectionName;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
            public string InfFileName;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
            public string DrvDescription;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 1)]
            public string HardwareID;
        }

        [DllImport("setupapi.dll", SetLastError = true)]
        private static extern IntPtr SetupDiCreateDeviceInfoList(IntPtr classGuid, IntPtr hwndParent);
        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "SetupDiOpenDeviceInfoW")]
        private static extern bool SetupDiOpenDeviceInfo(IntPtr set, string instanceId, IntPtr hwnd, int flags, ref SP_DEVINFO_DATA dev);
        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "SetupDiCreateDevRegKeyW")]
        private static extern IntPtr SetupDiCreateDevRegKey(IntPtr set, ref SP_DEVINFO_DATA dev, int scope, int hwProfile,
            int keyType, IntPtr infHandle, IntPtr infSectionName);
        [DllImport("setupapi.dll", SetLastError = true)]
        private static extern bool SetupDiSetSelectedDevice(IntPtr set, ref SP_DEVINFO_DATA dev);
        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "SetupDiGetDeviceInstallParamsW")]
        private static extern bool SetupDiGetDeviceInstallParams(IntPtr set, ref SP_DEVINFO_DATA dev, ref SP_DEVINSTALL_PARAMS p);
        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "SetupDiSetDeviceInstallParamsW")]
        private static extern bool SetupDiSetDeviceInstallParams(IntPtr set, ref SP_DEVINFO_DATA dev, ref SP_DEVINSTALL_PARAMS p);
        [DllImport("setupapi.dll", SetLastError = true)]
        private static extern bool SetupDiBuildDriverInfoList(IntPtr set, ref SP_DEVINFO_DATA dev, int driverType);
        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "SetupDiEnumDriverInfoW")]
        private static extern bool SetupDiEnumDriverInfo(IntPtr set, ref SP_DEVINFO_DATA dev, int driverType, int index, ref SP_DRVINFO_DATA drv);
        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "SetupDiGetDriverInfoDetailW")]
        private static extern bool SetupDiGetDriverInfoDetail(IntPtr set, ref SP_DEVINFO_DATA dev, ref SP_DRVINFO_DATA drv,
            IntPtr detail, int detailSize, out int requiredSize);
        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "SetupDiSetSelectedDriverW")]
        private static extern bool SetupDiSetSelectedDriver(IntPtr set, ref SP_DEVINFO_DATA dev, ref SP_DRVINFO_DATA drv);
        [DllImport("setupapi.dll", SetLastError = true)]
        private static extern bool SetupDiDestroyDriverInfoList(IntPtr set, ref SP_DEVINFO_DATA dev, int driverType);
        [DllImport("newdev.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool DiInstallDevice(IntPtr hwndParent, IntPtr set, ref SP_DEVINFO_DATA dev,
            ref SP_DRVINFO_DATA drv, int flags, out bool needReboot);

        // Serialize the radio-cycle operation, including calls made outside
        // Ds3PairingService._radioGate during driver installation. This gate
        // is part of the July 9 mitigation. It does not control BthPS3's
        // callback lifetimes.
        private static readonly object _cycleLock = new object();

        /// <summary>The two pads the WinUSB package binds, as the PID token
        /// the node search matches on.</summary>
        internal const string Ds3PidToken = "PID_0268";
        internal const string NavPidToken = "PID_042F";

        /// <summary><para>Every setup class a docked DS3 can occupy. A device node's
        /// class comes from the INF that OWNS it, not from the bus it hangs off, so
        /// the pad moves between these as its driver changes. Searching one class
        /// misses the pad in every state but that one.</para>
        ///
        /// <para>This list was a single entry, GUID_DEVCLASS_USB, and that is the one
        /// class a DS3 is never in (#265). GUID_DEVCLASS_USB holds host controllers,
        /// root hubs, hubs and composite parents. A USB function device bound to the
        /// inbox HidUsb sits in HIDCLASS, because HidUsb is installed by input.inf
        /// with Class=HIDClass. So the gate returned false for exactly the state it
        /// exists to detect, and the background auto-bind was unreachable from
        /// 4.0.1 through 4.1.0.</para>
        ///
        /// <para>Completeness here is safe because it does not decide anything. The
        /// SERVICE allowlist below is the gate, and it is unchanged: only an empty
        /// service or HidUsb is ever bound. Widening the search only lets the
        /// allowlist see a device it was always meant to judge.</para></summary>
        internal static readonly Guid[] Ds3HostClasses =
        {
            new Guid("745A17A0-74D3-11D0-B6FE-00A0C90F57DA"), // HIDCLASS: on inbox HidUsb
            new Guid("4D36E97E-E325-11CE-BFC1-08002BE10318"), // UNKNOWN: no driver bound
            new Guid("88BAE032-5A81-49F0-BC3D-A4FF138216D6"), // USBDEVICE: a WinUSB-class INF
            new Guid("36FC9E60-C465-11CF-8056-444553540000"), // USB: composite parents
        };

        /// <summary>Instance IDs of every present DS3 USB node, across every class it
        /// can be in. Duplicates are impossible (a node has exactly one class) so the
        /// union needs no de-duplication.</summary>
        private static IEnumerable<string> FindDs3UsbNodes(bool presentOnly = true)
            => FindSonyUsbNodes("PID_0268", presentOnly);

        /// <summary>Whether a pad of this PID is plugged into USB right now,
        /// on ANY driver.
        ///
        /// <para>The Navigation controller's discovery cannot go through HID.
        /// Binding it to WinUSB for the pairing ceremony (#277) removes its
        /// HID interface, so a HID-based search finds it the first time and
        /// never again, and the ceremony reported "No PS Move or Navigation
        /// controller found on USB" for a pad that was plugged in and
        /// working. The USB node is there on either driver.</para></summary>
        public static bool IsSonyPadOnUsb(string pidToken)
        {
            try { return FindSonyUsbNodes(pidToken).Any(); }
            catch { return false; }
        }

        /// <summary>As above for any Sony PID (the Move family shares the lane, #277).</summary>
        private static IEnumerable<string> FindSonyUsbNodes(string pidToken, bool presentOnly = true)
        {
            foreach (var cls in Ds3HostClasses)
            {
                IEnumerable<string> ids = null;
                try
                {
                    if (!Devcon.FindInDeviceClassByHardwareId(
                            cls, @"USB\VID_054C&" + pidToken, out ids, presentOnly, false))
                        continue;
                }
                catch { continue; }
                if (ids == null) continue;
                foreach (var id in ids) yield return id;
            }
        }

        /// <summary>Durable "a PS Move family device lives here" marker, the #265
        /// devnode logic extended to the Move (ZCM1 0x03D5, ZCM2 0x0C5E) and the
        /// Navigation controller (0x042F): their USB nodes persist as non-present
        /// devnodes after the pairing plug-in, and the PSM-patch policy needs the
        /// same protection for them that MachineHasDs3 gives the sixaxis (#277).</summary>
        public static bool MachineHasMoveFamily()
        {
            try
            {
                return FindSonyUsbNodes("PID_03D5", presentOnly: false).Any()
                    || FindSonyUsbNodes("PID_0C5E", presentOnly: false).Any()
                    || FindSonyUsbNodes("PID_042F", presentOnly: false).Any();
            }
            catch { return false; }
        }

        /// <summary><para>True when this machine has EVER had a DualShock 3 docked.
        /// A device node survives unplugging: Windows keeps it as a non-present
        /// devnode, which is why Device Manager has a "show hidden devices" mode.
        /// So this is a durable "a DS3 lives here" marker that needs no new
        /// persisted state of our own.</para>
        ///
        /// <para>It exists because AnyDs3Paired cannot answer the question the
        /// PSM-patch policy actually asks. That probe finds pads PADFORGE paired,
        /// by the BTHPORT VID/PID record its ceremony writes. A DS3 paired any
        /// other way has no such record at all: BthPS3 identifies pads by remote
        /// NAME and the pairing itself lives inside the controller, which stores
        /// the host radio's MAC. Measured on a machine whose DS3 connects over
        /// BthPS3 daily and has no BTHPORT record of any kind (#265 audit).</para>
        ///
        /// <para>Getting this wrong disarms PSM patching on exactly the machines
        /// that need it, so the pad silently stops connecting over Bluetooth.</para>
        /// </summary>
        public static bool MachineHasDs3()
        {
            try { return FindDs3UsbNodes(presentOnly: false).Any(); }
            catch { return false; }
        }

        /// <summary>True only when a USB DualShock 3 (VID_054C&amp;PID_0268) is present AND
        /// still on the inbox HID driver (or no driver), meaning nothing is driving it and
        /// it needs our WinUSB bind. This is the ALLOWLIST that keeps the background bind
        /// safe: it fires only for the one state where binding is both needed and harmless.
        ///
        /// <para>Whether an existing WinUSB binding is OURS is not decided here. The caller
        /// (<see cref="Common.Input.Ds3DirectService"/>) first calls FindWinUsbDs3, which
        /// matches our own INF's interface GUID {B35924D6-...}; if that hits, the pad is
        /// opened directly with no rebind. Ownership is a PERSISTED devnode binding
        /// (DEVPKEY_Device_Service), so it survives our process dying or never running.
        /// An abrupt close therefore leaves the pad on WinUSB and the next run just reopens
        /// it. This method is reached only when our interface is ABSENT, and it returns
        /// false for every non-inbox state, so anything else driving the pad (DsHidMini,
        /// whose UMDF2 service reads WUDFRd; ScpToolkit; a stray WinUSB binding with a
        /// different GUID) is left strictly alone. The explicit pairing dialog is the only
        /// path that force-rebinds (via <see cref="EnsureWinUsbBound"/>).</para></summary>
        public static bool IsUsbDs3NeedingWinUsb() => IsUsbDs3NeedingWinUsb(null);

        /// <summary>As above, narrating what it found. The decision was
        /// entirely silent, so a machine where the bind never fires produced
        /// no evidence of why (discussion #283 arrived with a DIAG that could
        /// not distinguish "no DS3 node" from "a node we declined to touch").
        /// The log fires only when the verdict CHANGES, so a 500 ms poll loop
        /// cannot flood the ring.</summary>
        public static bool IsUsbDs3NeedingWinUsb(Action<string> log)
            => IsUsbPadNeedingWinUsb(log, Ds3PidToken);

        /// <summary>As above for a named pad. The package covers the
        /// Navigation controller as well as the DS3, and each auto-bind must
        /// judge its OWN pad: asking about the DS3 while a Navigation
        /// controller is the thing plugged in answers no and the Navigation
        /// pad never gets bound.</summary>
        public static bool IsUsbPadNeedingWinUsb(Action<string> log, string pidToken)
        {
            try
            {
                var seen = new List<string>();
                bool needs = false;
                foreach (var id in FindSonyUsbNodes(pidToken))
                {
                    string svc;
                    try
                    {
                        var dev = PnPDevice.GetDeviceByInstanceId(id, DeviceLocationFlags.Normal);
                        svc = dev.GetProperty<string>(DevicePropertyKey.Device_Service) ?? string.Empty;
                    }
                    catch { continue; }
                    // Windows' own WinUSB did not take this node earlier in
                    // this run: only a Pair click tries it again.
                    if (InboxBindHeld(id)) { seen.Add((svc.Length == 0 ? "(no driver)" : svc) + ", held"); continue; }
                    seen.Add(svc.Length == 0 ? "(no driver)" : svc);
                    // Allowlist: bind ONLY on the inbox HID driver or no driver. Every
                    // other service (WINUSB, WUDFRd/DsHidMini, usbccgp on a composite
                    // parent, ...) is left alone. This is the real gate; the class
                    // sweep above only decides what gets shown to it.
                    if (svc.Length == 0 || svc.Equals("HidUsb", StringComparison.OrdinalIgnoreCase))
                        needs = true;
                }
                if (log != null)
                {
                    string verdict = seen.Count == 0
                        ? "no DS3 USB node present"
                        : $"DS3 USB node(s) on service {string.Join(", ", seen)} -> "
                          + (needs ? "needs the WinUSB bind" : "left alone");
                    if (verdict != _lastUsbVerdict) { _lastUsbVerdict = verdict; log(verdict); }
                }
                return needs;
            }
            catch { return false; }
        }

        private static string _lastUsbVerdict;

        /// <summary>How a Bluetooth host radio is attached, classified as
        /// BthPS3's setup classifies it (BthPS3Installer/RadioTransport.cs,
        /// which mirrors BthPS3PSM_QueryTransportType): on the USB enumerator,
        /// or on the Bluetooth Extensibility Transport (BTHX), a PCIe or UART
        /// radio bound to Windows' BthMini.sys, known by the MS_BTHX_BTHMINI
        /// compatible ID or the BthMini service. BthPS3PSM attaches to these
        /// two. Any other radio is Other.</summary>
        internal enum RadioTransport { Other, Usb, Bthx }

        internal static RadioTransport ClassifyRadioTransport(string enumeratorName,
            IEnumerable<string> compatibleIds, string serviceName)
        {
            if (string.Equals(enumeratorName, "USB", StringComparison.OrdinalIgnoreCase))
                return RadioTransport.Usb;
            if (compatibleIds != null
                && compatibleIds.Any(id => string.Equals(id, "MS_BTHX_BTHMINI", StringComparison.OrdinalIgnoreCase)))
                return RadioTransport.Bthx;
            if (string.Equals(serviceName, "BthMini", StringComparison.OrdinalIgnoreCase))
                return RadioTransport.Bthx;
            return RadioTransport.Other;
        }

        private static RadioTransport ClassifyRadioTransport(PnPDevice radio)
        {
            string enumerator = null, service = null;
            IEnumerable<string> compatible = null;
            try { enumerator = radio.GetProperty<string>(DevicePropertyKey.Device_EnumeratorName); } catch { }
            try { compatible = radio.CompatibleIds; } catch { }
            try { service = radio.GetProperty<string>(DevicePropertyKey.Device_Service); } catch { }
            return ClassifyRadioTransport(enumerator, compatible, service);
        }

        /// <summary>How a radio's stack is restarted, by its transport. A USB
        /// radio by a port cycle and a BTHX radio by removing its device node
        /// and enumerating it again, as BthPS3's setup restarts them
        /// (RestartRadioAndAwait, BthPS3 #137, PnPDevice.RemoveAndSetup). Any
        /// other radio the same way as a BTHX one: BthPS3's setup leaves such
        /// a radio for a restart of Windows, which PadForge never asks
        /// for.</summary>
        internal enum RadioRestart { PortCycle, RebuildStack }

        internal static RadioRestart ChooseRadioRestart(RadioTransport transport) =>
            transport == RadioTransport.Usb ? RadioRestart.PortCycle : RadioRestart.RebuildStack;

        /// <summary><para>Restarts the radio's stack the way its transport
        /// takes, so a freshly registered class lower filter (BthPS3PSM)
        /// attaches and an advertised service's node enumerates without a
        /// reboot. Returns false when nothing was restarted. Called under
        /// _cycleLock.</para>
        ///
        /// <para>PadForge's exit waits for it (<see cref="RepairGate"/>), and
        /// none begins once PadForge is closing: Windows keeps a radio that
        /// was left disabled off over a restart, and one that was removed
        /// away until something scans for hardware.</para>
        ///
        /// <para>A USB radio gets CyclePort (IOCTL_USB_HUB_CYCLE_PORT), and
        /// when the hub refuses it, a disable and enable of the radio's node.
        /// That fallback is real hardware behavior: on a MediaTek MT7925 the
        /// port cycle failed, the filter never attached, the advertised
        /// service's node never enumerated, and the install reported failure
        /// until the user toggled the adapter by hand in Device Manager
        /// (2026-08-06 arcade-PC rehearsal).</para>
        ///
        /// <para>Any other radio has its node removed and enumerated again
        /// (<see cref="RebuildWithRetry"/>), and a removal Windows refuses is
        /// tried once more and then reported as refused. Whatever the
        /// transport, a restart can leave Windows' Bluetooth enumerator
        /// unable to load again when a program keeps a removed Bluetooth
        /// device open. The callers check for that once the radio is back
        /// (<see cref="ReloadEnumerator"/>).</para></summary>
        private static bool RestartRadioStack(PnPDevice radio, Action<string> log, string portCycleDone)
            => RestartRadio(s_repairs, () => RestartRadioNow(radio, log, portCycleDone), log);

        /// <summary>One radio restart inside a stretch of
        /// <paramref name="gate"/>. False, with none made, once PadForge is
        /// closing.</summary>
        internal static bool RestartRadio(RepairGate gate, Func<bool> restart, Action<string> log)
        {
            if (!gate.Enter())
            {
                log("PadForge is closing, so it does not restart the Bluetooth radio.");
                return false;
            }
            try { return restart(); }
            finally { gate.Leave(); }
        }

        /// <summary>The restart itself. Only <see cref="RestartRadioStack"/>
        /// calls it.</summary>
        private static bool RestartRadioNow(PnPDevice radio, Action<string> log, string portCycleDone)
        {
            RadioTransport transport = ClassifyRadioTransport(radio);
            if (ChooseRadioRestart(transport) == RadioRestart.RebuildStack)
            {
                if (!RebuildWithRetry(radio.RemoveAndSetup, IsRemovalVetoed, log, Thread.Sleep))
                    return false;
                log(transport == RadioTransport.Bthx
                    ? "Bluetooth radio restarted by enumerating it again (a radio on Windows' BthMini driver)."
                    : "Bluetooth radio restarted by enumerating it again (a radio on neither USB nor BthMini).");
                return true;
            }

            // RadioRestart.PortCycle: a radio on USB.
            try
            {
                radio.ToUsbPnPDevice().CyclePort();
                log(portCycleDone);
                return true;
            }
            catch (Exception ex)
            {
                log("Radio port cycle refused (" + ex.Message + "). Toggling the adapter instead.");
            }
            radio.Disable();
            Thread.Sleep(500);
            radio.Enable();
            log("Bluetooth radio toggled off and on.");
            return true;
        }

        /// <summary>Reboot-free radio re-enumeration, the restart its
        /// transport takes (<see cref="RestartRadioStack"/>), then a wait for
        /// the radio to answer again. False when no restart was made: Windows
        /// refused it, it failed, there is no radio, or PadForge is closing.
        /// True when it was, a radio that is slow to come back
        /// included.</summary>
        public static bool CycleBluetoothRadio(Action<string> log)
        {
            if (OffLimitsForTest) return false;
            bool restarted = false;
            try
            {
                lock (_cycleLock)
                {
                    if (!Devcon.FindByInterfaceGuid(RadioInterface, out PnPDevice radio))
                    {
                        log("No Bluetooth radio to cycle.");
                        return false;
                    }
                    // Every Bluetooth device drops for seconds: the connection
                    // overlays wait for them to settle (#600 item 42).
                    PadForge.Engine.OwnDrops.Settle();
                    restarted = RestartRadioStack(radio, log, "Bluetooth radio re-enumerated.");
                }
            }
            catch (Exception ex) { log("Radio cycle failed: " + ex.Message); }
            finally
            {
                // A cycle returns before the radio is BACK, and everything the
                // install does next needs it: advertising the profile service
                // needs a radio handle, and arming PSM patching needs the
                // filter re-attached to it. Returning early made the very next
                // step log "No radio to advertise the service on" and carry on
                // as though the install had worked, so BthPS3Service was never
                // advertised and the pad had nothing to connect to (observed
                // in the arcade-PC log, 0.7 s after this call returned).
                if (!WaitForBluetoothRadio(20000))
                    log("WARNING: the Bluetooth radio did not come back after the cycle.");

                // The MIRROR trap on FAST radios (bench-observed 2026-08-07,
                // Intel AX211): CyclePort returns while the OLD radio and
                // filter instances still answer, so both this radio wait and
                // any PSM control-device probe pass instantly against the
                // DYING instances. Everything verified in that window is a
                // corpse: patching armed on it evaporates with the old
                // instance, the fresh filter attaches DISARMED
                // (AutoEnableFilter=0 makes arming ours alone), and the pad
                // can only flash until something re-arms. Sit out the
                // teardown horizon so callers only ever probe and arm
                // post-cycle reality.
                Thread.Sleep(3000);

                // A program that kept a removed Bluetooth device open keeps
                // Windows' Bluetooth enumerator from loading again, and then
                // no classic Bluetooth device can appear.
                ReloadEnumeratorAfterRestart(log);
            }
            return restarted;
        }

        /// <summary>Waits for a Bluetooth radio handle to be obtainable. This
        /// is the readiness signal for anything that talks to the radio, and
        /// it is NOT the same as the devnode existing.</summary>
        public static bool WaitForBluetoothRadio(int timeoutMs) =>
            WaitForCondition(() =>
            {
                var p = new BLUETOOTH_FIND_RADIO_PARAMS
                { dwSize = (uint)Marshal.SizeOf<BLUETOOTH_FIND_RADIO_PARAMS>() };
                IntPtr find = BluetoothFindFirstRadio(ref p, out IntPtr radio);
                if (find == IntPtr.Zero) return false;
                CloseHandle(radio);
                BluetoothFindRadioClose(find);
                return true;
            }, timeoutMs, 500);

        // Leave the transient PDO's removal to BthPS3's disconnect path.
        // Forced removal adds teardown churn to the operation investigated
        // after the July 9 crash. A radio cycle does not establish lifetime
        // protection for outstanding callbacks (#204).

        // ── BR/EDR link-key anchor (remembered-device persistence) ────────────────

        // Fixed non-zero 16-byte key. bthport only needs a link-key VALUE to exist for
        // the device MAC to flag it remembered+authenticated (BDIF_PAIRED); the DS3 does
        // no SSP so the value is never validated over the air. That remembered state is
        // what makes bthport serve the injected Name to BthPS3's IOCTL_BTH_GET_DEVICE_INFO
        // on every connect instead of overwriting it with the clone's blank over-air name,
        // and what keeps the Devices record from being pruned on radio re-enumeration.
        // Hardware-confirmed 2026-07-09 (rem/auth flags flipped, identified as SIXAXIS, no
        // encryption block). Constant is ScpToolkit's BdLink (GlobalConfiguration.cs).
        private static readonly byte[] Ds3LinkKey =
            { 0x56, 0xE8, 0x81, 0x38, 0x08, 0x06, 0x51, 0x41, 0xC0, 0x7F, 0x12, 0xAA, 0xD9, 0x66, 0x3C, 0xCE };

        private const string BthPortKeysKey =
            @"SYSTEM\CurrentControlSet\Services\BTHPORT\Parameters\Keys\";
        private const string BthPortDevicesKey =
            @"SYSTEM\CurrentControlSet\Services\BTHPORT\Parameters\Devices\";
        private const string DS3_REMOTE_NAME = "PLAYSTATION(R)3 Controller";

        /// <summary>
        /// Writes the full remembered-device record for the DS3 so BthPS3 identifies it
        /// on every connect. Three parts, all hardware-confirmed load-bearing 2026-07-09:
        ///   1. Name/VID/PID into Devices\&lt;mac&gt;.
        ///   2. The Devices record's OWNER set to SYSTEM. bthport prunes device records
        ///      it doesn't own on radio re-enumeration, so an admin-owned record is
        ///      dropped and the pad stops identifying; a SYSTEM-owned record is kept.
        ///   3. A synthetic link key under Keys\&lt;radiomac&gt; flags the pad
        ///      remembered+authenticated so the stored Name is served instead of the
        ///      clone's blank over-air name.
        /// All native, from the elevated (admin, not SYSTEM) app: SYSTEM-ACL'd keys are
        /// written through REG_OPTION_BACKUP_RESTORE and the owner is set with
        /// SeTakeOwnership/SeRestore, both held by the elevated token.
        /// </summary>
        public static bool WriteRememberedDeviceRecord(byte[] radioMacBigEndian, string deviceMacHex, Action<string> log)
            => WriteRememberedDeviceRecord(radioMacBigEndian, deviceMacHex, DS3_REMOTE_NAME, 0x0268, log);

        /// <summary>Family-aware variant (#277): the stored Name is what BthPS3
        /// matches the incoming connection against (its SupportedNames lists,
        /// BthPS3.inf:111-115), so a Move must be remembered as "Motion
        /// Controller" and a Navigation as "Navigation Controller" or the
        /// profile driver routes it to the wrong category.</summary>
        public static bool WriteRememberedDeviceRecord(byte[] radioMacBigEndian, string deviceMacHex,
            string remoteName, int pid, Action<string> log)
        {
            if (OffLimitsForTest) return false;
            PurgeForeignDeviceRecord(radioMacBigEndian, deviceMacHex, log);
            if (!WriteDeviceNameRecord(deviceMacHex, remoteName, pid, log)) return false;
            if (!SetDeviceRecordOwnerToSystem(deviceMacHex, log)) return false;
            return WriteLinkKeyAnchor(radioMacBigEndian, deviceMacHex, log);
        }

        /// <summary>Deletes a pre-existing BTHPORT record for this address when
        /// it is NOT one PadForge wrote (no VID value). bthport builds skeleton
        /// records (FingerprintString, DynamicCachedServices) for devices it
        /// has merely seen, and grafting our identity onto such a skeleton did
        /// not survive the ceremony's radio cycle on the 2026-08-18 bench: the
        /// reload pruned the whole record back to nothing while the proven DS3
        /// ceremony always started clean. Write on a fresh key instead.</summary>
        private static void PurgeForeignDeviceRecord(byte[] radioMacBigEndian, string deviceMacHex, Action<string> log)
        {
            try
            {
                using var sub = Registry.LocalMachine.OpenSubKey(BthPortDevicesKey + deviceMacHex);
                if (sub == null) return;                     // no record: nothing to purge
                if (sub.GetValue("VID") is int) return;      // ours (or a real pairing): keep
                log?.Invoke("A foreign skeleton record exists for this address; clearing it before writing.");
                DeleteRememberedDeviceRecord(radioMacBigEndian, deviceMacHex, log);
            }
            catch (Exception ex) { log?.Invoke("Skeleton record check failed: " + ex.Message); }
        }

        /// <summary>BthPS3 ships with Move support DISABLED: IsMOTIONSupported
        /// defaults to 0 (measured on the 2026-08-18 bench; the SIXAXIS gate
        /// defaults to 1, which is why the DS3 never hit this). The driver
        /// drops every Motion-controller connection at that gate: the pad's
        /// page reached bthport (the BTHENUM device node appeared) and BthPS3
        /// never saw it. Ensures the MOTION and NAVIGATION gates are open;
        /// returns true when anything changed, in which case the caller's
        /// radio cycle makes the driver reload it.</summary>
        public static bool EnsureMoveFamilySupportEnabled(Action<string> log)
        {
            if (OffLimitsForTest) return false;
            bool changed = false;
            try
            {
                using var key = Registry.LocalMachine.OpenSubKey(
                    @"SYSTEM\CurrentControlSet\Services\BthPS3\Parameters", writable: true);
                if (key == null) return false;
                foreach (string name in new[] { "IsMOTIONSupported", "IsNAVIGATIONSupported" })
                {
                    if (key.GetValue(name) is int v && v != 0) continue;
                    key.SetValue(name, 1, RegistryValueKind.DWord);
                    changed = true;
                    log?.Invoke($"BthPS3 {name} was disabled; enabled it (takes effect at the next radio restart).");
                }
            }
            catch (Exception ex) { log?.Invoke("BthPS3 Move-support gate check failed: " + ex.Message); }
            return changed;
        }

        /// <summary>Post-cycle proof that the remembered-device record is still
        /// on disk with PadForge's identity. The 2026-08-18 bench showed a
        /// record that was written, confirmed, and then silently pruned by the
        /// radio re-enumeration; every ceremony now measures instead of
        /// assuming.</summary>
        public static bool VerifyRememberedDeviceRecord(string deviceMacHex, Action<string> log)
        {
            try
            {
                using var sub = Registry.LocalMachine.OpenSubKey(BthPortDevicesKey + deviceMacHex);
                bool ok = sub?.GetValue("VID") is int vid && vid == 0x054C && sub.GetValue("Name") != null;
                log?.Invoke(ok
                    ? "Device record verified after the radio cycle."
                    : "Device record MISSING after the radio cycle: bthport pruned it. The pairing is incomplete.");
                return ok;
            }
            catch (Exception ex) { log?.Invoke("Record verification failed: " + ex.Message); return false; }
        }

        // Name/VID/PID via REG_OPTION_BACKUP_RESTORE, so a pre-existing SYSTEM-owned
        // record from an earlier pairing can still be overwritten by the elevated app.
        private static bool WriteDeviceNameRecord(string deviceMacHex, string remoteName, int pid, Action<string> log)
        {
            if (OffLimitsForTest) return false;
            EnablePrivilege("SeBackupPrivilege");
            EnablePrivilege("SeRestorePrivilege");
            int rc = RegCreateKeyEx(HKLM, BthPortDevicesKey + deviceMacHex, 0, null,
                REG_OPTION_BACKUP_RESTORE, KEY_READ | KEY_WRITE, IntPtr.Zero, out IntPtr hk, out _);
            if (rc != 0) { log($"Opening the device record failed (rc={rc})."); return false; }
            try
            {
                // Every value's return code is checked. These used to be
                // fire-and-forget, and a Move record on the bench (2026-08-18,
                // 48f07bed1049) ended up carrying bthport's own bookkeeping but
                // none of our Name/VID/PID, invisible to the family unpair and
                // the PSM policy, with nothing in any log to say why.
                byte[] ascii = System.Text.Encoding.ASCII.GetBytes(remoteName);
                byte[] name = new byte[ascii.Length + 1];
                Array.Copy(ascii, name, ascii.Length);
                int rcName = RegSetValueEx(hk, "Name", 0, REG_BINARY, name, name.Length);
                int rcVid = RegSetValueEx(hk, "VID", 0, REG_DWORD, BitConverter.GetBytes(0x054C), 4);
                int rcPid = RegSetValueEx(hk, "PID", 0, REG_DWORD, BitConverter.GetBytes(pid), 4);
                if (rcName != 0 || rcVid != 0 || rcPid != 0)
                {
                    log($"Writing the device record values failed (Name rc={rcName}, VID rc={rcVid}, PID rc={rcPid}).");
                    return false;
                }
                log($"Device record written: Name=\"{remoteName}\", VID=054C, PID={pid:X4}.");
                return true;
            }
            finally { RegCloseKey(hk); }
        }

        // Owner -> SYSTEM (S-1-5-18). Requires SeRestore to assign an owner other than
        // the caller; SeTakeOwnership to touch the record's security at all.
        private static bool SetDeviceRecordOwnerToSystem(string deviceMacHex, Action<string> log)
        {
            if (OffLimitsForTest) return false;
            EnablePrivilege("SeTakeOwnershipPrivilege");
            EnablePrivilege("SeRestorePrivilege");
            if (!ConvertStringSidToSid("S-1-5-18", out IntPtr pSid)) { log("SID convert failed."); return false; }
            try
            {
                int rc = SetNamedSecurityInfo(@"MACHINE\" + BthPortDevicesKey + deviceMacHex,
                    SE_REGISTRY_KEY, OWNER_SECURITY_INFORMATION, pSid, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
                if (rc != 0) { log($"Setting the record owner failed (rc={rc})."); return false; }
                return true;
            }
            finally { LocalFree(pSid); }
        }

        /// <summary>Grants BUILTIN\Administrators full control of an HKLM key
        /// whose ownership we have just taken. Ownership alone confers only
        /// WRITE_DAC, so without this step every subsequent operation on a
        /// SYSTEM-owned key still fails with ERROR_ACCESS_DENIED.</summary>
        private static void GrantAdministratorsFullControl(string subKey, Action<string> log)
        {
            if (OffLimitsForTest) return;
            try
            {
                using var key = Registry.LocalMachine.OpenSubKey(subKey,
                    RegistryKeyPermissionCheck.ReadWriteSubTree,
                    System.Security.AccessControl.RegistryRights.ChangePermissions);
                if (key == null) return;
                var sec = key.GetAccessControl();
                sec.AddAccessRule(new System.Security.AccessControl.RegistryAccessRule(
                    new System.Security.Principal.SecurityIdentifier(
                        System.Security.Principal.WellKnownSidType.BuiltinAdministratorsSid, null),
                    System.Security.AccessControl.RegistryRights.FullControl,
                    System.Security.AccessControl.InheritanceFlags.ContainerInherit,
                    System.Security.AccessControl.PropagationFlags.None,
                    System.Security.AccessControl.AccessControlType.Allow));
                key.SetAccessControl(sec);
            }
            catch (Exception ex) { log?.Invoke("Granting access to the record failed: " + ex.Message); }
        }

        /// <summary>Deletes the DS3's remembered-device record + link key for a clean
        /// unpair. The Devices subkey is SYSTEM-owned, so ownership is taken back to
        /// Administrators first (SeTakeOwnership/SeRestore) before the delete.</summary>
        public static void DeleteRememberedDeviceRecord(byte[] radioMacBigEndian, string deviceMacHex, Action<string> log)
        {
            if (OffLimitsForTest) return;
            try
            {
                EnablePrivilege("SeTakeOwnershipPrivilege");
                EnablePrivilege("SeRestorePrivilege");
                if (ConvertStringSidToSid("S-1-5-32-544", out IntPtr admins)) // BUILTIN\Administrators
                {
                    try
                    {
                        SetNamedSecurityInfo(@"MACHINE\" + BthPortDevicesKey + deviceMacHex,
                            SE_REGISTRY_KEY, OWNER_SECURITY_INFORMATION, admins, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
                    }
                    finally { LocalFree(admins); }
                }
                // Taking OWNERSHIP does not grant access. The record is written
                // SYSTEM-owned so bthport keeps it, and becoming its owner only
                // earns the RIGHT to rewrite its DACL: the delete still fails
                // with ERROR_ACCESS_DENIED until Administrators is actually
                // granted control. That is the rc=5 in the arcade-PC log, and
                // it is why an unpair left the record behind and the user had
                // to delete it by hand before a second pairing would take.
                GrantAdministratorsFullControl(BthPortDevicesKey + deviceMacHex, log);

                // Log a nonzero rc the way WriteLinkKeyAnchor does. Discarding
                // it meant an unpair that silently left the device record in
                // place reported success, and the next pair attempt then hit a
                // stale record with nothing in the log to explain it.
                // RegDeleteKey does NOT recurse, and bthport's device record
                // carries subkeys, so it answered ERROR_ACCESS_DENIED no matter
                // how the permissions were fixed: rc=5 kept appearing after the
                // ownership AND the DACL grant were both in place. Delete the
                // tree instead, and fall back to the flat call so a record with
                // no children still goes if the managed path is refused.
                int rcDel = 0;
                try
                {
                    Registry.LocalMachine.DeleteSubKeyTree(
                        BthPortDevicesKey + deviceMacHex, throwOnMissingSubKey: false);
                }
                catch (Exception ex)
                {
                    rcDel = RegDeleteKey(HKLM, BthPortDevicesKey + deviceMacHex);
                    if (rcDel != 0)
                        log($"Removing the device record failed (rc={rcDel}; {ex.Message}).");
                }
                if (rcDel == 0 && Registry.LocalMachine.OpenSubKey(BthPortDevicesKey + deviceMacHex) != null)
                    log("Removing the device record left it in place.");
            }
            catch (Exception ex) { log("Removing the device record failed: " + ex.Message); }
            DeleteLinkKeyAnchor(radioMacBigEndian, deviceMacHex, log);
        }

        /// <summary>Writes the link-key value that anchors the DS3's Name record in
        /// bthport's remembered-device set. Value name = device MAC (12 lowercase hex),
        /// under Keys\&lt;radiomac&gt;. The Keys subtree is SYSTEM-ACL'd, so it is opened
        /// with REG_OPTION_BACKUP_RESTORE after enabling the (held-but-disabled) backup
        /// and restore privileges of the elevated token.</summary>
        public static bool WriteLinkKeyAnchor(byte[] radioMacBigEndian, string deviceMacHex, Action<string> log)
        {
            IntPtr hk = OpenKeysBackupRestore(radioMacBigEndian, log);
            if (hk == IntPtr.Zero) return false;
            try
            {
                int rc = RegSetValueEx(hk, deviceMacHex, 0, REG_BINARY, Ds3LinkKey, Ds3LinkKey.Length);
                if (rc != 0) { log($"Writing the pairing key failed (rc={rc})."); return false; }
                return true;
            }
            finally { RegCloseKey(hk); }
        }

        /// <summary>Whether this address has a link-key anchor under the given
        /// radio, the half of a pairing that makes the device REMEMBERED and
        /// authenticated rather than merely described.
        ///
        /// <para>A device record without it is not a pairing: Windows lists no
        /// Bluetooth device and the pad cannot connect. It is also what a
        /// ceremony leaves behind when it writes the name and then fails, and
        /// the dock auto-pair used to treat that debris as "already paired"
        /// and refuse to repair it, so the pad stayed unpairable until someone
        /// deleted the record by hand (owner-reported for a Navigation
        /// controller).</para></summary>
        public static bool HasLinkKeyAnchor(byte[] radioMacBigEndian, string deviceMacHex)
        {
            if (radioMacBigEndian == null || string.IsNullOrEmpty(deviceMacHex)) return false;
            // Through the SAME backup-privileged handle the writer uses. The
            // Keys subtree is SYSTEM-owned, so an ordinary elevated
            // Registry.OpenSubKey returns null and every pairing then looks
            // keyless: the dock re-paired on every plug, and the re-pair
            // collided with the reader that had already reopened the pad
            // (err=5). Measured, not reasoned.
            IntPtr hk = OpenKeysBackupRestore(radioMacBigEndian, null);
            if (hk == IntPtr.Zero) return false;
            try
            {
                int cb = 0;
                int rc = RegQueryValueEx(hk, deviceMacHex, IntPtr.Zero, out _, null, ref cb);
                return rc == 0 && cb > 0;
            }
            catch { return false; }
            finally { RegCloseKey(hk); }
        }

        /// <summary>Removes the link-key anchor for a clean unpair.</summary>
        public static void DeleteLinkKeyAnchor(byte[] radioMacBigEndian, string deviceMacHex, Action<string> log)
        {
            IntPtr hk = OpenKeysBackupRestore(radioMacBigEndian, log);
            if (hk == IntPtr.Zero) return;
            try { RegDeleteValue(hk, deviceMacHex); }
            finally { RegCloseKey(hk); }
        }

        private static IntPtr OpenKeysBackupRestore(byte[] radioMacBigEndian, Action<string> log)
        {
            // The open creates the radio's key where there is none, so the
            // test host makes none: the answer of a refused open.
            if (OffLimitsForTest) return IntPtr.Zero;
            EnablePrivilege("SeBackupPrivilege");
            EnablePrivilege("SeRestorePrivilege");
            var sb = new System.Text.StringBuilder(radioMacBigEndian.Length * 2);
            foreach (byte b in radioMacBigEndian) sb.Append(b.ToString("x2"));
            int rc = RegCreateKeyEx(HKLM, BthPortKeysKey + sb, 0, null, REG_OPTION_BACKUP_RESTORE,
                KEY_READ | KEY_WRITE, IntPtr.Zero, out IntPtr hk, out _);
            // Null-safe: the anchor probe passes no logger, and a bare call
            // here threw on the one path that matters (a refused open), so a
            // failed read surfaced as a null reference that aborted the dock's
            // whole auto-pair instead of answering that there is no anchor.
            if (rc != 0) { log?.Invoke($"Opening the pairing-key store failed (rc={rc})."); return IntPtr.Zero; }
            return hk;
        }

        // ── install helpers ──────────────────────────────────────────────────────

        /// <summary>The DriverVer version stamped into an INF, or null when
        /// the line is absent or unreadable. The INF is the bundle's only
        /// version source: no constant in code has to move on a bump.</summary>
        internal static Version ParseInfDriverVersion(string infText)
        {
            if (string.IsNullOrEmpty(infText)) return null;
            foreach (string raw in infText.Split('\n'))
            {
                string line = raw.Trim();
                if (!line.StartsWith("DriverVer", StringComparison.OrdinalIgnoreCase)) continue;
                int eq = line.IndexOf('=');
                if (eq < 0) continue;
                string value = line.Substring(eq + 1);
                int comma = value.IndexOf(',');
                string ver = (comma >= 0 ? value.Substring(comma + 1) : value).Trim();
                int semi = ver.IndexOf(';');
                if (semi >= 0) ver = ver.Substring(0, semi).Trim();
                return Version.TryParse(ver, out var parsed) ? parsed : null;
            }
            return null;
        }

        /// <summary>True only when both versions are known and the bundle is
        /// strictly newer. An unreadable installed version means leave the
        /// machine's driver alone.</summary>
        internal static bool ShouldUpgrade(Version installed, Version bundled)
            => installed != null && bundled != null && bundled > installed;

        /// <summary>True when launch replaces the installed BthPS3 with the
        /// bundle: installed, older than the bundle, and not under DsHidMini,
        /// whose own setup installs and updates the stack it shares.</summary>
        internal static bool ShouldUpgradeAtStartup(bool installedService, bool dsHidMini, Version installed, Version bundled)
            => installedService && !dsHidMini && ShouldUpgrade(installed, bundled);

        /// <summary>True when the stack may be replaced now: the probe of
        /// BthPS3's children ran and found no PlayStation controller connected
        /// over Bluetooth. Replacing it cycles the radio, and under BthPS3
        /// 2.12.0 to 3.2.0 a PlayStation controller torn down on Bluetooth is
        /// the 0x10D bugcheck (nefarius/BthPS3#182).</summary>
        internal static bool MayReplaceDriversNow(bool probed, int children) => probed && children == 0;

        /// <summary>DriverVer of the bundled BthPS3.inf, read from the embedded
        /// resource, so launch compares versions without extracting the
        /// bundle.</summary>
        internal static Version BundledBthPs3Version()
        {
            // The LogicalName carries MSBuild's RecursiveDir, whose separator
            // is the build machine's, so the name is matched either way.
            var asm = Assembly.GetExecutingAssembly();
            string name = asm.GetManifestResourceNames().FirstOrDefault(n =>
                n.Replace('\\', '/').Equals("BthPS3.BthPS3/BthPS3.inf", StringComparison.OrdinalIgnoreCase));
            if (name == null) return null;
            using Stream s = asm.GetManifestResourceStream(name);
            if (s == null) return null;
            using var reader = new StreamReader(s);
            return ParseInfDriverVersion(reader.ReadToEnd());
        }

        /// <summary>Launch: a machine that paired a pad under an older bundle
        /// keeps that driver until the next pairing, and a pad already paired
        /// is rarely paired again, so the fix a newer bundle carries never
        /// arrived. Replaces an older install while no PlayStation controller
        /// is connected over Bluetooth, the HIDMaestro driver's launch-time
        /// install being the precedent. New PlayStation links are refused first,
        /// so none forms between the check and the radio cycle, and the
        /// startup reconcile that follows arms the filter again.</summary>
        internal static void UpgradeAtStartupIfOlder(Action<string> log)
        {
            if (!ShouldUpgradeAtStartup(IsProfileDriverInstalled(), IsDsHidMiniInstalled(),
                    InstalledBthPs3Version(), BundledBthPs3Version()))
                return;
            RequestPsmPatching(false, log);
            UpgradeInstalledDriversIfOlder(log);
        }

        /// <summary>File version of the BthPS3.sys the installed service points
        /// at through its ImagePath, or null.</summary>
        internal static Version InstalledBthPs3Version()
        {
            try
            {
                using var k = Registry.LocalMachine.OpenSubKey(ServicesRoot + @"\BthPS3");
                string image = k?.GetValue("ImagePath") as string;
                if (string.IsNullOrEmpty(image)) return null;
                string path = image.Trim('"');
                const string sysRoot = @"\SystemRoot\";
                if (path.StartsWith(sysRoot, StringComparison.OrdinalIgnoreCase))
                    path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), path.Substring(sysRoot.Length));
                else if (path.StartsWith(@"\??\", StringComparison.Ordinal))
                    path = path.Substring(4);
                else if (!Path.IsPathRooted(path))
                    path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), path);
                if (!File.Exists(path)) return null;
                string fv = System.Diagnostics.FileVersionInfo.GetVersionInfo(path).FileVersion;
                return Version.TryParse(fv, out var v) ? v : null;
            }
            catch { return null; }
        }

        /// <summary>Re-runs the three bundled INFs when the bundle's DriverVer
        /// is newer than the installed BthPS3.sys, then cycles the radio so the
        /// PSM filter and the profile driver reload on the new binaries. The
        /// install call forces the INF (DIIRFLAG_FORCE_INF), so matching
        /// devices take the package without waiting for a rank decision. A
        /// failure is logged and the machine keeps the driver it had. When
        /// Windows refuses the radio restart, the older driver stays in memory
        /// until the next one, and the log says so.</summary>
        private static void UpgradeInstalledDriversIfOlder(Action<string> log)
        {
            try
            {
                string dir = ExtractDrivers();
                string inf = Path.Combine(dir, "BthPS3", "BthPS3.inf");
                Version bundled = File.Exists(inf) ? ParseInfDriverVersion(File.ReadAllText(inf)) : null;
                Version installed = InstalledBthPs3Version();
                if (!ShouldUpgrade(installed, bundled)) return;
                bool probed = TryProbeBthPs3Children(out int children, out _, out _);
                if (!MayReplaceDriversNow(probed, children))
                {
                    log(probed
                        ? $"PlayStation Bluetooth drivers stay at {installed} while a PlayStation controller is connected over Bluetooth. They update at the next start or pairing with none connected."
                        : $"PlayStation Bluetooth drivers stay at {installed}: PadForge could not check for a PlayStation controller connected over Bluetooth.");
                    return;
                }
                log($"Updating PlayStation Bluetooth drivers from {installed} to {bundled}...");
                InstallInf(Path.Combine(dir, "BthPS3PSM", "BthPS3PSM.inf"), log);
                InstallInf(inf, log);
                InstallInf(Path.Combine(dir, "BthPS3", "BthPS3_PDO_NULL_Device.inf"), log);
                bool restarted = CycleBluetoothRadio(log);
                EnsureConsumerParams();
                log(UpgradeResult(InstalledBthPs3Version(), bundled, restarted));
            }
            catch (Exception ex)
            {
                log("Could not update the PlayStation Bluetooth drivers: " + ex.Message);
            }
        }

        /// <summary>The upgrade's last line. <paramref name="now"/> is read
        /// from the driver's file, so it says nothing of what is loaded until
        /// the radio has restarted.</summary>
        internal static string UpgradeResult(Version now, Version bundled, bool restarted)
        {
            string nowText = now?.ToString() ?? "unknown";
            if (now == null || now < bundled)
                return $"PlayStation Bluetooth drivers still report {nowText}. A restart may finish the update.";
            return restarted
                ? $"PlayStation Bluetooth drivers are now {nowText}."
                : $"PlayStation Bluetooth drivers {nowText} are installed and load at the next Bluetooth restart.";
        }

        private static void InstallInf(string infPath, Action<string> log)
        {
            if (OffLimitsForTest) throw new InvalidOperationException("The test host installs no driver.");
            if (!File.Exists(infPath)) throw new FileNotFoundException("Bundled driver missing", infPath);
            Devcon.Install(infPath, out bool reboot);
            if (reboot) log("(a reboot was requested by " + Path.GetFileName(infPath) + ")");
        }

        /// <summary><para>Writes BthPS3's consumer parameters. Opens the key,
        /// never creates it: BthPS3 reads these at load, so writing them
        /// against a driver that is not installed cannot take effect, and the
        /// write itself would MANUFACTURE a Services\BthPS3 key with no
        /// ImagePath. That shell then reads as an installed service to any
        /// existence check and permanently blocks the install that would make
        /// the values meaningful. Its twin EnsurePadForgeOwnsPsmPatch has
        /// always opened rather than created, and said so; this one did not,
        /// and that divergence is what shipped the 2026-08-06 dead
        /// stack.</para>
        ///
        /// <para>The service check comes FIRST, then CreateSubKey: BthPS3.inf
        /// writes Parameters itself (RawPDO 0 / ExclusivePDO 1, the defaults
        /// these lines override), so on a healthy install the subkey is
        /// already there, and creating it under a REAL service is safe
        /// either way. What must never happen is creating the parent.</para>
        ///
        /// <para>Writes the consumer overrides, returning true when it
        /// actually CHANGED something. The caller needs that answer: BthPS3
        /// reads RawPDO when it builds the child PDO, so a fresh write has to
        /// be followed by a re-enumeration or the running driver keeps serving
        /// the INF's defaults (RawPDO=0), and a non-raw child is a child that
        /// needs a function driver no INF here can supply.</para></summary>
        private static bool EnsureConsumerParams()
        {
            if (OffLimitsForTest) return false;
            if (!IsServiceInstalled("BthPS3")) return false;
            using var key = Registry.LocalMachine.CreateSubKey(BthPs3ParamsKey, writable: true);
            if (key == null) return false;
            // The RAW-PDO pair is subject to the SAME coexistence policy as
            // AutoEnableFilter below, and used not to be (audit 2026-08-08,
            // lens 1v: a guard applied to one value of a set the policy
            // owns). RawPDO=1 makes BthPS3 enumerate its DS3 children with
            // NO function driver (BthPS3 BusLogic.c reads the value per
            // child and marks the PDO raw), which is exactly what PadForge
            // needs and exactly what DsHidMini cannot live with: its INF
            // binds a UMDF stack to that same normal
            // BTHPS3BUS\...&Dev&VID_054C&PID_0268 child. Writing it on a
            // DsHidMini machine would silently kill their Bluetooth DS3s at
            // the next re-enumeration.
            bool dsHidMini = IsDsHidMiniInstalled();
            bool changed = false;
            if (!dsHidMini)
            {
                changed = !(key.GetValue("RawPDO") is int raw && raw == 1)
                       || !(key.GetValue("ExclusivePDO") is int excl && excl == 0);
                key.SetValue("RawPDO", 1, RegistryValueKind.DWord);       // enumerate with no function driver
                key.SetValue("ExclusivePDO", 0, RegistryValueKind.DWord); // allow our shared open
            }
            // AutoEnableFilter=0 disables BthPS3's automatic arming on its
            // next load (Bluetooth.Context.c:279-311). The running driver
            // keeps its cached setting, and another consumer can still arm
            // the filter. PSM-off affects new requests, not existing channels
            // or callbacks. AutoDisableFilter keeps its default value.
            //
            // NOT on a DsHidMini system (audit 2026-07-24, lens 1r): the
            // coexistence policy says PadForge never owns arming there,
            // because their DS3s connect only while patching is armed and
            // leave no BTHPORT record for AnyDs3Paired to find. Writing the
            // override here would re-take the ownership
            // ReconcilePsmPatchForCrashSafety just repaired, and it
            // outlives PadForge. The install/pair path is the one caller
            // that reached this line without consulting the policy.
            if (!dsHidMini)
                key.SetValue("AutoEnableFilter", 0, RegistryValueKind.DWord);
            return changed;
        }

        /// <summary>Arms PSM patching, waiting up to 20 s for the filter
        /// to attach. Every arm site follows either an install or a radio
        /// cycle, and the control device is absent while the filter
        /// re-attaches, so an arm with no wait is an arm that may do
        /// nothing. Returns the number of radios patched; 0 is failure.</summary>
        private static int EnsurePsmPatch(Action<string> log) => SetPsmPatching(true, log, 20000);

        /// <summary>True when the BthPS3 profile driver service is installed
        /// (the stack that carries the DS3 over Bluetooth): one registry read
        /// of the service's ImagePath. The crash-safety reconcile no-ops when
        /// this is false.</summary>
        public static bool IsBthPs3Installed() => IsServiceInstalled("BthPS3");

        /// <summary><para>True when Nefarius DsHidMini is installed. DsHidMini is
        /// a UMDF driver (its INF's AddService entries are the generic WUDFRd /
        /// mshidumdf reflector, dshidmini.inf), so there is no "dshidmini"
        /// service key to probe. Gates the PSM-patch crash policy: a DsHidMini
        /// system's DS3s connect through BthPS3 patching, so the normal policy
        /// keeps it armed there. Wii pairing can temporarily pause it.
        /// The 2026-07-24 coexistence audit found that startup disarming
        /// was breaking foreign DsHidMini setups whose pads leave no BTHPORT
        /// VID/PID record for AnyDs3Paired to find.</para>
        ///
        /// <para>What is NOT a marker, and used to be: the driver's config root
        /// at %ProgramData%\DsHidMini. That directory is created by the driver
        /// for its settings and SURVIVES uninstall, the way application config
        /// normally does, so on its own it is a leftover rather than evidence.
        /// Accepting it meant a machine that had removed DsHidMini still read as
        /// having it, which flipped PsmPatchPolicy to never-own / always-armed
        /// and silently disabled the #204 crash-safety mitigation. Confirmed on
        /// a machine with the folder present, no driver package, and no service
        /// (#265 audit).</para>
        ///
        /// <para>Both markers below are evidence the driver is actually THERE,
        /// not that it once was.</para></summary>
        public static bool IsDsHidMiniInstalled()
        {
            // 1. The driver package in the store. Authoritative both ways:
            //    DsHidMini installs by INF so the key exists while it does, and
            //    an uninstall (pnputil /delete-driver) removes it.
            try
            {
                if (HasDriverPackage(DriverPackageFolders(), "dshidmini.inf")) return true;
            }
            catch { /* fall through to the live-device probe */ }

            // 2. A pad this machine is driving with it RIGHT NOW. DsHidMini's INF
            //    binds the UMDF reflector, so such a node's service reads WUDFRd.
            //    Belt and braces for a store read that failed above.
            try
            {
                foreach (var id in FindDs3UsbNodes())
                {
                    try
                    {
                        var dev = PnPDevice.GetDeviceByInstanceId(id, DeviceLocationFlags.Normal);
                        string svc = dev.GetProperty<string>(DevicePropertyKey.Device_Service) ?? string.Empty;
                        if (svc.Equals("WUDFRd", StringComparison.OrdinalIgnoreCase))
                            return true;
                    }
                    catch { }
                }
            }
            catch { }

            return false;
        }

        /// <summary>Restores BthPS3's own PSM-patch auto-arm by deleting the
        /// AutoEnableFilter override (the driver default is TRUE,
        /// BthPS3 Bluetooth.Context.c:279, read from the registry only when
        /// present). The repair half of the DsHidMini coexistence policy: a
        /// PadForge build before 2026-07-24 took sole ownership
        /// (AutoEnableFilter=0) on every BthPS3 system, which left foreign
        /// DsHidMini setups unable to re-arm on their own. Idempotent; no-op
        /// when the value is absent. Takes effect on the next BthPS3 load;
        /// SetPsmPatching drives the immediate state.</summary>
        public static void RestoreBthPs3AutoArm()
        {
            if (OffLimitsForTest) return;
            try
            {
                using var key = Registry.LocalMachine.OpenSubKey(BthPs3ParamsKey, writable: true);
                if (key != null && key.GetValue("AutoEnableFilter") != null)
                    key.DeleteValue("AutoEnableFilter", throwOnMissingValue: false);
            }
            catch { /* best effort; SetPsmPatching still governs the live state */ }
        }

        /// <summary>Sets AutoEnableFilter=0 for the next BthPS3 load. The
        /// running driver caches this setting at initialization, so changing
        /// the registry does not stop its current auto-arming behavior
        /// (Bluetooth.Context.c:279, L2CAP.Connect.c:242). Other consumers can
        /// also request patching. SetPsmPatching controls the immediate state.
        /// Writes only when the value is not already 0 and never creates the
        /// Parameters key.</summary>
        public static void EnsurePadForgeOwnsPsmPatch()
        {
            if (OffLimitsForTest) return;
            try
            {
                using var key = Registry.LocalMachine.OpenSubKey(BthPs3ParamsKey, writable: true);
                if (key != null && !(key.GetValue("AutoEnableFilter") is int v && v == 0))
                    key.SetValue("AutoEnableFilter", 0, RegistryValueKind.DWord);
            }
            catch { /* best effort; SetPsmPatching still governs the live state */ }
        }

        /// <summary><para>Waits for the PSM filter's control device to be
        /// open-able. A radio cycle detaches and re-attaches the filter, and
        /// the device is absent for the seconds in between, so anything that
        /// arms patching straight after a cycle must wait or it silently
        /// no-ops.</para>
        ///
        /// <para>This is the readiness signal that matters. The BthPS3
        /// SERVICE key existing does not imply the filter is attached, and
        /// waiting on the key alone left the first pairing on a clean machine
        /// arming patching into a closed window: the DS3 was then refused and
        /// flashed forever, and only a SECOND run of the ceremony worked,
        /// because by then patching had been armed once and the filter
        /// restores its per-radio state across cycles (observed end to end on
        /// the 2026-08-06 arcade-PC rehearsal).</para></summary>
        public static bool WaitForPsmControlDevice(int timeoutMs) =>
            WaitForCondition(IsPsmFilterPresent, timeoutMs, 500);

        /// <summary>Requests PSM patching on all filter instances. The filter
        /// rewrites new L2CAP HID connection requests (Filter.c:157-205), not
        /// existing channels. Returns the number of accepted toggles, or zero
        /// when unavailable or deferred by a Wii scan. Callers that need the
        /// distinction use RequestPsmPatching. Readback verifies actual state.</summary>
        public static int SetPsmPatching(bool enable, Action<string> log, int waitForFilterMs = 0)
            => RequestPsmPatching(enable, log, waitForFilterMs).AppliedRadios;

        internal static PsmPatchRequestResult RequestPsmPatching(bool enable, Action<string> log, int waitForFilterMs = 0)
        {
            var messages = new System.Collections.Generic.List<string>();
            var result = PsmCoordinator.Apply(enable,
                () => SetPsmPatchingCore(enable, messages.Add, waitForFilterMs));
            if (result.Deferred)
                messages.Add("PSM enabling deferred until Wii pairing finishes.");
            // Callers can forward these messages to UI code. Do that after the
            // native operation has released the coordinator lock.
            foreach (string message in messages) log?.Invoke(message);
            return result;
        }

        private static int SetPsmPatchingCore(bool enable, Action<string> log, int waitForFilterMs)
        {
            if (OffLimitsForTest) return 0;
            if (waitForFilterMs > 0 && !IsPsmFilterPresent())
                WaitForPsmControlDevice(waitForFilterMs);

            IntPtr h = CreateFile(PsmControlPath, GENERIC_READ | GENERIC_WRITE, FILE_SHARE_RW,
                IntPtr.Zero, OPEN_EXISTING, FILE_FLAG_NO_BUFFERING | FILE_FLAG_WRITE_THROUGH, IntPtr.Zero);
            if (h == INVALID_HANDLE)
            {
                log?.Invoke($"PSM control device not present; cannot {(enable ? "enable" : "disable")} patching.");
                return 0;
            }
            try
            {
                uint toggleCode = enable
                    ? IOCTL_BTHPS3PSM_ENABLE_PSM_PATCHING
                    : IOCTL_BTHPS3PSM_DISABLE_PSM_PATCHING;

                int count = 0;
                // Drive the sweep off the toggle IOCTL itself: the filter
                // completes it with STATUS_NO_SUCH_DEVICE for an index past the
                // last radio (Sideband.c:317, WdfCollectionGetItem == NULL).
                // Index 0 is always attempted, exactly as the proven single-
                // radio path did, so nothing regresses on a one-radio host. The
                // 32 cap is a spin guard; no host has that many radios. The
                // NO_SUCH_DEVICE early-out is only an optimization: attempting a
                // bad index is a harmless no-op, so correctness never depends on
                // the exact Win32 error mapping.
                for (int index = 0; index < 32; index++)
                {
                    byte[] payload = new byte[4]; // { ULONG DeviceIndex }
                    BitConverter.GetBytes(index).CopyTo(payload, 0);
                    if (DeviceIoControl(h, toggleCode, payload, payload.Length, null, 0, out _, IntPtr.Zero))
                    {
                        count++;
                        continue;
                    }
                    if (Marshal.GetLastWin32Error() == ERROR_NO_SUCH_DEVICE) break;
                }
                log?.Invoke($"PSM patching {(enable ? "enabled" : "disabled")} on {count} radio(s).");
                return count;
            }
            finally { CloseHandle(h); }
        }

        // ── native BluetoothSetLocalServiceInfo (the one Bluetooth-specific call) ──

        /// <summary>Advertises the BthPS3 profile service, which is what makes
        /// BTHENUM spawn the PDO that loads BthPS3.sys. Returns false when the
        /// advertisement did not happen: without it there is no profile
        /// driver, so the pad's connection reaches nothing and it flashes
        /// forever.</summary>
        private static bool EnableBthPs3Service(Action<string> log)
        {
            if (OffLimitsForTest) return false;
            // Wait for the radio rather than reading its absence as "no radio
            // exists". This ran 0.7 s after a radio cycle and took the early
            // exit, silently skipping the advertisement.
            if (!WaitForBluetoothRadio(20000))
            {
                log("No radio to advertise the service on.");
                return false;
            }
            var fp = new BLUETOOTH_FIND_RADIO_PARAMS { dwSize = (uint)Marshal.SizeOf<BLUETOOTH_FIND_RADIO_PARAMS>() };
            IntPtr hFind = BluetoothFindFirstRadio(ref fp, out IntPtr hRadio);
            if (hFind == IntPtr.Zero) { log("No radio to advertise the service on."); return false; }
            try
            {
                EnablePrivilege("SeLoadDriverPrivilege");
                var info = new BLUETOOTH_LOCAL_SERVICE_INFO { Enabled = 1, szName = BthPs3ServiceName };
                uint rc = BluetoothSetLocalServiceInfo(hRadio, ref BthPs3ServiceGuidLocal, 0, ref info);
                log(rc == 0 ? "Profile service advertised." : $"Advertise service rc={rc}.");
                return rc == 0;
            }
            finally { CloseHandle(hRadio); BluetoothFindRadioClose(hFind); }
        }

        // ref needs a static field (can't ref a readonly through a property).
        private static Guid BthPs3ServiceGuidLocal = new Guid("1cb831ea-79cd-4508-b0fc-85f7c85ae8e0");

        private static void EnablePrivilege(string name, bool enable = true)
        {
            if (!OpenProcessToken(GetCurrentProcess(), TOKEN_ADJUST_PRIVILEGES | TOKEN_QUERY, out IntPtr tok)) return;
            try
            {
                if (!LookupPrivilegeValue(null, name, out LUID luid)) return;
                var tp = new TOKEN_PRIVILEGES { PrivilegeCount = 1, Luid = luid, Attributes = enable ? SE_PRIVILEGE_ENABLED : 0 };
                AdjustTokenPrivileges(tok, false, ref tp, 0, IntPtr.Zero, IntPtr.Zero);
            }
            finally { CloseHandle(tok); }
        }

        // ── embedded driver extraction ─────────────────────────────────────────────

        private static string _extractedDir;
        internal static string ExtractDrivers()
        {
            if (_extractedDir != null && Directory.Exists(_extractedDir)) return _extractedDir;
            string root = Path.Combine(Path.GetTempPath(), "PadForge", "BthPS3Drivers");
            var asm = Assembly.GetExecutingAssembly();
            foreach (string res in asm.GetManifestResourceNames().Where(n => n.StartsWith("BthPS3.", StringComparison.Ordinal)))
            {
                // LogicalName "BthPS3.BthPS3PSM/BthPS3PSM.inf" -> path under root.
                // Both architecture folders (x64, ARM64) are extracted beside each
                // INF. One INF carries NTamd64 and NTarm64 sections and Windows
                // installs the one matching the machine, so the choice is never ours.
                string rel = res.Substring("BthPS3.".Length).Replace('/', Path.DirectorySeparatorChar);
                string dest = Path.Combine(root, rel);
                Directory.CreateDirectory(Path.GetDirectoryName(dest));
                using Stream s = asm.GetManifestResourceStream(res);
                using FileStream fs = File.Create(dest);
                s.CopyTo(fs);
            }
            _extractedDir = root;
            return root;
        }

        // ── service helpers ───────────────────────────────────────────────────────

        /// <summary><para>True when a kernel service is REALLY installed, which
        /// means its key carries an ImagePath. The key's mere existence is not
        /// the same question: any write under
        /// Services\&lt;name&gt;\&lt;anything&gt; creates the parent on the way
        /// down, so a settings write against a driver that is not installed
        /// yet leaves a key that looks exactly like an installed service to a
        /// null check.</para>
        ///
        /// <para>That is not hypothetical. On a fresh machine (2026-08-06)
        /// Services\BthPS3 held nothing but the Parameters subkey PadForge
        /// itself had written, with no ImagePath, no Start and no Type. The
        /// old check returned true, EnsureInstalled short-circuited its whole
        /// eight-step install forever, the profile service was never
        /// advertised, no PDO ever spawned, PSM patching could never arm, and
        /// the DualShock 3 sat flashing because the inbox HID stack refused
        /// its L2CAP connection. Get-Service reported NOT INSTALLED the entire
        /// time.</para></summary>
        private static bool IsServiceInstalled(string name)
        {
            using var services = Registry.LocalMachine.OpenSubKey(ServicesRoot);
            return IsServiceInstalled(services, name);
        }

        private const string ServicesRoot = @"SYSTEM\CurrentControlSet\Services";

        /// <summary>Polls a condition to completion or timeout. Exists because
        /// PnP driver installation is asynchronous and a one-shot probe races
        /// it; internal so the poll arithmetic is testable.</summary>
        internal static bool WaitForCondition(Func<bool> probe, int timeoutMs, int pollMs)
        {
            long deadline = Environment.TickCount64 + timeoutMs;
            while (true)
            {
                if (probe()) return true;
                if (Environment.TickCount64 >= deadline) return false;
                Thread.Sleep(pollMs);
            }
        }

        /// <summary>The predicate itself, against any services root, so the
        /// contract is testable without writing to HKLM.</summary>
        internal static bool IsServiceInstalled(RegistryKey servicesRoot, string name)
        {
            using var k = servicesRoot?.OpenSubKey(name);
            return k?.GetValue("ImagePath") != null;
        }

        /// <summary>True for the damaged shape above: a BthPS3 key with no
        /// ImagePath. Distinct from "absent", because absent is the normal
        /// first-run state and needs no repair, while this one blocks the
        /// install that would fix it.</summary>
        private static bool HasOrphanedBthPs3Key()
        {
            using var services = Registry.LocalMachine.OpenSubKey(ServicesRoot);
            return HasOrphanedServiceKey(services, "BthPS3");
        }

        /// <summary>Present but not a service. Deliberately NOT the negation of
        /// IsServiceInstalled: absent is the normal first-run state and needs
        /// no repair, while present-without-ImagePath blocks the install that
        /// would fix it.</summary>
        internal static bool HasOrphanedServiceKey(RegistryKey servicesRoot, string name)
        {
            using var k = servicesRoot?.OpenSubKey(name);
            return k != null && k.GetValue("ImagePath") == null;
        }

        // ── removal (Settings > Drivers > BthPS3 Bluetooth > Uninstall) ─────────
        //
        // BthPS3's own setup removes it in this order (BthPS3Installer/
        // CustomActions.cs UninstallDrivers): the filter's class registration,
        // the profile service's advertisement, the radio off, a restart of the
        // radio device, the three driver packages, the radio on. That setup
        // leaves the two driver services and the binaries their INFs copy to
        // System32\drivers (DefaultDestDir = 12), which go here too, as does
        // the WinUSB package PadForge gives PlayStation 3 controllers and the
        // certificate that signs it. BthPS3Removal runs the steps. Each one
        // that changes the PC is refused in the test host, like the install.

        /// <summary>The services BthPS3's two drivers run as.</summary>
        internal static readonly string[] BthPs3Services = { "BthPS3", "BthPS3PSM" };

        /// <summary>The INF names of BthPS3's three driver packages, as its
        /// own removal matches them in the driver store.</summary>
        internal static readonly string[] BthPs3Infs = { "bthps3.inf", "bthps3_pdo_null_device.inf", "bthps3psm.inf" };

        /// <summary>The INF name of the WinUSB package PadForge gives the
        /// PlayStation 3 controller and the Navigation controller.</summary>
        internal const string Ds3WinUsbInf = "ds3_winusb.inf";

        /// <summary>The signer the driver database records for every package
        /// PadForge signs (<see cref="EnsureSigningCertificate"/>).</summary>
        internal const string PadForgeSigner = Ds3CertFriendlyName;

        /// <summary>The display name BthPS3's own setup registers
        /// (BthPS3Installer/InstallScript.cs ProductName).</summary>
        internal const string BthPs3SetupName = "Nefarius BthPS3 Bluetooth Drivers";

        /// <summary>True while either BthPS3 driver is installed with its
        /// package (<see cref="IsAnyBthPs3DriverInstalled(BthPs3Reads)"/>),
        /// where <see cref="IsBthPs3Installed"/> asks about the profile
        /// driver's service alone. The service reads come first, so a PC
        /// without BthPS3 reads no driver database on the Settings row's
        /// five-second timer, and a PC with it reads the database only
        /// after a change.</summary>
        internal static bool IsAnyBthPs3DriverInstalled() => IsAnyBthPs3DriverInstalled(s_bthPs3Reads);

        /// <summary>The reads behind the Settings row's answer, each a
        /// test's to replace.</summary>
        internal sealed class BthPs3Reads
        {
            /// <summary>Whether a driver's service has an ImagePath.</summary>
            public Func<string, bool> ServiceInstalled = name =>
            {
                try
                {
                    using var services = Registry.LocalMachine.OpenSubKey(ServicesRoot);
                    return IsServiceInstalled(services, name);
                }
                catch { return false; }
            };
            /// <summary>The driver database's package folders.</summary>
            public Func<string[]> PackageFolders = DriverPackageFolders;
            /// <summary>How many device changes Windows has reported.</summary>
            public Func<int> DeviceChanges = () => PadForge.Common.Input.DeviceChanges.Count;

            private readonly object _gate = new();
            private string[] _folders;
            private int _foldersChanges;

            /// <summary>The package folders, read again only when no list
            /// is kept or a device changed since the kept one.</summary>
            internal string[] FoldersNow()
            {
                lock (_gate)
                {
                    int changes = DeviceChanges();
                    if (_folders != null && changes == _foldersChanges) return _folders;
                    _folders = PackageFolders() ?? Array.Empty<string>();
                    _foldersChanges = changes;
                    return _folders;
                }
            }

            /// <summary>Drops the kept list, after PadForge's own BthPS3
            /// install or removal.</summary>
            internal void Forget()
            {
                lock (_gate) _folders = null;
            }
        }

        private static readonly BthPs3Reads s_bthPs3Reads = new();

        /// <summary>Drops the Settings row's kept package list, after
        /// PadForge installed or removed BthPS3.</summary>
        internal static void ForgetBthPs3Packages() => s_bthPs3Reads.Forget();

        /// <summary>The Settings row's answer: either driver's service with
        /// its package in the driver database. The service reads run on
        /// each call. The driver database, which holds every package on the
        /// PC, is read once, and again only after a device change
        /// (<see cref="PadForge.Common.Input.DeviceChanges"/>) or PadForge's
        /// own install or removal of BthPS3, so the 5 s timer reads none of
        /// it while nothing changes.</summary>
        internal static bool IsAnyBthPs3DriverInstalled(BthPs3Reads reads)
        {
            string[] folders = null;
            foreach (var (service, inf) in BthPs3Drivers)
            {
                if (!reads.ServiceInstalled(service)) continue;
                folders ??= reads.FoldersNow();
                if (folders.Any(f => f.StartsWith(inf + "_", StringComparison.OrdinalIgnoreCase))) return true;
            }
            return false;
        }

        /// <summary>The two keys that list the driver store's packages, each
        /// package a subkey named for its FileRepository folder. Windows keeps
        /// part of its driver database under SYSTEM and part in the DRIVERS
        /// hive. On a desktop (2026-12-02) pnputil /enum-drivers listed 115
        /// third-party packages: 74 under the first key, 69 under the second,
        /// and the two together were exactly those 115. BthPS3's packages
        /// were under the second key alone there and on an ARM64 Surface, so
        /// a read of the first alone took an installed BthPS3 for none, and
        /// every DualShock 3 pairing installed it again with two extra radio
        /// restarts.</summary>
        private static readonly string[] DriverPackagesKeys =
        {
            @"SYSTEM\DriverDatabase\DriverPackages",
            @"DRIVERS\DriverDatabase\DriverPackages",
        };

        /// <summary>Every package folder the driver database lists, under
        /// either key. Empty when neither can be read.</summary>
        internal static string[] DriverPackageFolders() => DriverPackageFolders(path =>
        {
            using var key = Registry.LocalMachine.OpenSubKey(path);
            return key?.GetSubKeyNames();
        });

        /// <summary>The folders <paramref name="subKeyNames"/> reads under
        /// each key, once each. A key that cannot be read adds none.</summary>
        internal static string[] DriverPackageFolders(Func<string, string[]> subKeyNames)
        {
            var folders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string path in DriverPackagesKeys)
            {
                try { folders.UnionWith(subKeyNames(path) ?? Array.Empty<string>()); }
                catch { }
            }
            return folders.ToArray();
        }

        /// <summary>Each BthPS3 driver's service and the package that
        /// installs it.</summary>
        private static readonly (string Service, string Inf)[] BthPs3Drivers =
        {
            ("BthPS3", "bthps3.inf"), ("BthPS3PSM", "bthps3psm.inf"),
        };

        /// <summary>
        /// Whether either BthPS3 driver is installed: its service with an
        /// ImagePath, and its package in the driver database. BthPS3's own
        /// removal deletes the packages from the driver store and leaves the
        /// two services and their binaries (BthPS3Installer/CustomActions.cs
        /// UninstallDrivers, DriverStore.RemoveDriver, which is
        /// DriverStoreOfflineDeleteDriverPackage on the store alone in
        /// Nefarius.Utilities.DeviceManagement v6.1.0
        /// src/Drivers/DriverStore.cs), so a service alone is no install.
        /// </summary>
        internal static bool IsAnyBthPs3DriverInstalled(RegistryKey services, IEnumerable<string> packageFolders)
            => BthPs3Drivers.Any(d => IsServiceInstalled(services, d.Service) && HasDriverPackage(packageFolders, d.Inf));

        /// <summary>Whether the profile driver is installed: the BthPS3
        /// service with an ImagePath, and bthps3.inf in the driver
        /// database. A pairing over a service left without its package takes
        /// the full install, whose last step advertises the profile service
        /// that BthPS3's removal turned off.</summary>
        internal static bool IsProfileDriverInstalled(RegistryKey services, IEnumerable<string> packageFolders)
            => IsServiceInstalled(services, "BthPS3") && HasDriverPackage(packageFolders, "bthps3.inf");

        private static bool IsProfileDriverInstalled()
        {
            try
            {
                using var services = Registry.LocalMachine.OpenSubKey(ServicesRoot);
                return IsProfileDriverInstalled(services, DriverPackageFolders());
            }
            catch { return false; }
        }

        /// <summary>Whether the driver database holds a package of this INF:
        /// a folder named <c>&lt;inf&gt;_&lt;arch&gt;_&lt;hash&gt;</c>
        /// (<see cref="DriverPackageFolders()"/>).</summary>
        internal static bool HasDriverPackage(IEnumerable<string> packageFolders, string infName)
        {
            if (packageFolders == null) return false;
            string prefix = infName + "_";
            return packageFolders.Any(folder => folder != null && folder.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>One package the driver database lists, under either of
        /// <see cref="DriverPackagesKeys"/>: the driver store folder it sits
        /// in, which is its key's name, its published oem INF, the INF's own
        /// name, its provider and its signer.</summary>
        internal readonly record struct DriverPackage(string Folder, string Published, string InfName, string Provider, string Signer)
        {
            /// <summary>The package's INF in the driver store.</summary>
            internal string RepositoryInf => Path.Combine(Environment.SystemDirectory, "DriverStore", "FileRepository", Folder, InfName);
        }

        /// <summary>Every package in the driver database, under either key,
        /// each once. Empty when neither can be read.</summary>
        internal static List<DriverPackage> ReadDriverPackages()
        {
            var list = new List<DriverPackage>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string path in DriverPackagesKeys)
            {
                try
                {
                    using var pkgs = Registry.LocalMachine.OpenSubKey(path);
                    if (pkgs == null) continue;
                    foreach (string folder in pkgs.GetSubKeyNames())
                    {
                        if (seen.Contains(folder)) continue;
                        using var k = pkgs.OpenSubKey(folder);
                        if (k == null) continue;
                        seen.Add(folder);
                        list.Add(new DriverPackage(folder, k.GetValue("") as string, k.GetValue("InfName") as string,
                            k.GetValue("Provider") as string, k.GetValue("SignerName") as string));
                    }
                }
                catch { }
            }
            return list;
        }

        /// <summary>Whether BthPS3PSM is a lower filter of the Bluetooth
        /// class.</summary>
        internal static bool IsBthPs3ClassFilterRegistered()
        {
            try
            {
                var filters = DeviceClassFilters.GetLower(BluetoothClass);
                return filters != null && filters.Any(f => f.Equals("BthPS3PSM", StringComparison.OrdinalIgnoreCase));
            }
            catch { return false; }
        }

        /// <summary>The product code of BthPS3's own setup, found by its
        /// display name in the machine's list of installed programs, with
        /// that name and its version. Null when that setup did not install
        /// BthPS3, which PadForge then installed itself.</summary>
        internal static string FindBthPs3Setup(out string displayName)
        {
            displayName = null;
            try
            {
                using var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
                using var root = hklm.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall");
                if (root == null) return null;
                foreach (string code in root.GetSubKeyNames())
                {
                    if (!Guid.TryParse(code, out _)) continue;
                    using var k = root.OpenSubKey(code);
                    string name = k?.GetValue("DisplayName") as string;
                    if (!string.Equals(name, BthPs3SetupName, StringComparison.OrdinalIgnoreCase)) continue;
                    string version = k.GetValue("DisplayVersion") as string;
                    displayName = string.IsNullOrEmpty(version) ? name : name + " " + version;
                    return code;
                }
            }
            catch { }
            return null;
        }

        /// <summary>Whether PadForge's signing certificate is in any of the
        /// three machine stores <see cref="EnsureSigningCertificate"/> adds
        /// it to.</summary>
        internal static bool HasSigningCertificate()
        {
            try
            {
                foreach (var name in new[] { StoreName.My, StoreName.Root, StoreName.TrustedPublisher })
                {
                    using var store = new X509Store(name, StoreLocation.LocalMachine);
                    store.Open(OpenFlags.ReadOnly | OpenFlags.OpenExistingOnly);
                    var all = store.Certificates;
                    try
                    {
                        var found = all.Find(X509FindType.FindBySubjectDistinguishedName, Ds3CertSubject, false);
                        bool any = found.Count > 0;
                        CloseAll(found);
                        if (any) return true;
                    }
                    finally { CloseAll(all); }
                }
            }
            catch { }
            return false;
        }

        /// <summary>Runs BthPS3's own setup's removal, quietly and with no
        /// restart (msiexec /x). It removes the drivers itself
        /// (InstallScript.cs ProjectOnAfterInstall calls UninstallDrivers),
        /// and the files, updater and event manifests it put on the PC.
        /// Returns msiexec's exit code: 0, 3010 when Windows finishes it at
        /// the next start, 1605 when the product was gone already, -1 when
        /// it did not end within ten minutes.</summary>
        internal static int UninstallBthPs3Setup(string productCode, Action<string> log)
        {
            if (OffLimitsForTest) return -1;
            var (code, output) = RunTool(Path.Combine(Environment.SystemDirectory, "msiexec.exe"),
                $"/x {productCode} /qn /norestart", Environment.SystemDirectory, 10 * 60 * 1000);
            log($"BthPS3's own uninstaller exited with {code}." + (string.IsNullOrEmpty(output) ? "" : " " + output));
            return code;
        }

        /// <summary>Takes BthPS3PSM out of the Bluetooth class's lower
        /// filters, so the radio's stack starts without it from its next
        /// restart.</summary>
        internal static void RemoveBthPs3ClassFilter(Action<string> log)
        {
            if (OffLimitsForTest) return;
            DeviceClassFilters.RemoveLower(BluetoothClass, "BthPS3PSM");
            log("Removed the PSM filter's registration.");
        }

        /// <summary>Stops advertising the BthPS3 profile service, which takes
        /// away the device BthPS3.sys serves (HostRadio.DisableService, the
        /// call <see cref="EnableBthPs3Service"/> makes with Enabled 1).
        /// False when no radio answered or the call failed.</summary>
        internal static bool DisableBthPs3Service(Action<string> log)
        {
            if (OffLimitsForTest) return false;
            var fp = new BLUETOOTH_FIND_RADIO_PARAMS { dwSize = (uint)Marshal.SizeOf<BLUETOOTH_FIND_RADIO_PARAMS>() };
            IntPtr hFind = BluetoothFindFirstRadio(ref fp, out IntPtr hRadio);
            if (hFind == IntPtr.Zero) { log("No radio to withdraw the profile service from."); return false; }
            try
            {
                EnablePrivilege("SeLoadDriverPrivilege");
                var info = new BLUETOOTH_LOCAL_SERVICE_INFO { Enabled = 0, szName = BthPs3ServiceName };
                uint rc = BluetoothSetLocalServiceInfo(hRadio, ref BthPs3ServiceGuidLocal, 0, ref info);
                log(rc == 0 ? "Profile service withdrawn." : $"Withdraw service rc={rc}.");
                return rc == 0;
            }
            finally { CloseHandle(hRadio); BluetoothFindRadioClose(hFind); }
        }

        // CTL_CODE(FILE_DEVICE_BLUETOOTH 0x41, 0x461, METHOD_BUFFERED,
        // FILE_ANY_ACCESS): the switch Windows' own Bluetooth toggle throws
        // (Nefarius.Utilities.Bluetooth HostRadio.IoctlSetRadioState).
        private const uint IOCTL_BTH_SET_RADIO_STATE = 0x411184;

        /// <summary>Switches the radio off (4) or on (2), as HostRadio's
        /// DisableRadio and EnableRadio do. Off has the radio's bus driver
        /// report every child absent, so the stack above it unloads. An off
        /// radio gives BluetoothFindFirstRadio no handle, so the radio is
        /// opened by its device interface, as HostRadio's constructor opens
        /// one. False when there is no radio or the switch failed.</summary>
        internal static bool SetRadioOn(bool on, Action<string> log)
        {
            if (OffLimitsForTest) return false;
            try
            {
                if (!Devcon.FindByInterfaceGuid(RadioInterface, out string path, out _))
                {
                    log("No Bluetooth radio to switch " + (on ? "on." : "off."));
                    return false;
                }
                IntPtr h = CreateFile(path, GENERIC_READ | GENERIC_WRITE, FILE_SHARE_RW, IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);
                if (h == INVALID_HANDLE)
                {
                    log($"Could not open the Bluetooth radio ({Marshal.GetLastWin32Error()}).");
                    return false;
                }
                try
                {
                    byte[] state = { (byte)(on ? 0x02 : 0x04), 0, 0, 0 };
                    bool ok = DeviceIoControl(h, IOCTL_BTH_SET_RADIO_STATE, state, state.Length, null, 0, out _, IntPtr.Zero);
                    log(ok ? $"Bluetooth radio switched {(on ? "on" : "off")}."
                           : $"Could not switch the Bluetooth radio {(on ? "on" : "off")} ({Marshal.GetLastWin32Error()}).");
                    return ok;
                }
                finally { CloseHandle(h); }
            }
            catch (Exception ex)
            {
                log("Could not switch the Bluetooth radio: " + ex.Message);
                return false;
            }
        }

        /// <summary>Restarts the radio device while the radio is switched
        /// off, so its stack starts again without the PSM filter, the step
        /// BthPS3's own removal takes with HostRadio.RestartRadioDevice and a
        /// wait for the radio's interface to arrive (RestartRadioAndAwait,
        /// 30 seconds). The restart is the one the radio's transport takes
        /// (<see cref="RestartRadioStack"/>). The wait is for the interface to
        /// go and come back, since an off radio gives no handle, and is
        /// skipped only when no restart was made.</summary>
        internal static void RestartOffRadio(Action<string> log)
        {
            if (OffLimitsForTest) return;
            bool restarting = false;
            try
            {
                lock (_cycleLock)
                {
                    if (!Devcon.FindByInterfaceGuid(RadioInterface, out PnPDevice radio))
                    {
                        log("No Bluetooth radio to restart.");
                        return;
                    }
                    restarting = true;
                    // Every Bluetooth device drops for seconds: the connection
                    // overlays wait for them to settle (#600 item 42).
                    PadForge.Engine.OwnDrops.Settle();
                    restarting = RestartRadioStack(radio, log, "Bluetooth radio restarted.");
                }
            }
            catch (Exception ex) { log("Radio restart failed: " + ex.Message); }
            finally
            {
                // The old instance answers for a moment after the cycle
                // returns (CycleBluetoothRadio's MIRROR note), so the wait is
                // for it to leave, briefly, and then for the new one.
                if (restarting)
                {
                    static bool Present() => Devcon.FindByInterfaceGuid(RadioInterface, out PnPDevice _);
                    WaitForCondition(() => !Present(), 5000, 100);
                    if (!WaitForCondition(Present, 30000, 500))
                        log("WARNING: the Bluetooth radio did not come back after the restart.");
                    Thread.Sleep(3000);
                    ReloadEnumeratorAfterRestart(log);
                }
            }
        }

        /// <summary>Deletes one of BthPS3's packages from the driver store
        /// by its INF there, the call BthPS3's own removal makes for each of
        /// its packages once the stack is down (DriverStore.RemoveDriver:
        /// DriverStoreOfflineDeleteDriverPackage).</summary>
        internal static void RemoveBthPs3Package(DriverPackage package, Action<string> log)
        {
            if (OffLimitsForTest) return;
            Nefarius.Utilities.DeviceManagement.Drivers.DriverStore.RemoveDriver(package.RepositoryInf);
            log($"Removed {package.Published} ({package.InfName}).");
        }

        /// <summary>Uninstalls one of PadForge's packages from the devices it
        /// serves and deletes it from the driver store (Devcon.DeleteDriver:
        /// DiUninstallDriver, then SetupUninstallOEMInf with
        /// SUOI_FORCEDELETE), as VendorUsbDriverInstaller.Restore gives a node
        /// back. A docked PlayStation 3 controller goes back to the driver
        /// Windows gives it.</summary>
        internal static void DeletePadForgePackage(DriverPackage package, Action<string> log)
        {
            if (OffLimitsForTest) return;
            string path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "INF", package.Published);
            Devcon.DeleteDriver(package.Published, path, forceDelete: true);
            log($"Removed {package.Published} ({package.InfName}).");
        }

        /// <summary>Deletes a driver's service. A key the Service Control
        /// Manager does not know, the shape <see cref="HasOrphanedServiceKey"/>
        /// names, is deleted from the registry. A service whose driver is
        /// still loaded is only marked, and Windows deletes it when it next
        /// starts: true then.</summary>
        internal static bool DeleteDriverService(string name, Action<string> log)
        {
            if (OffLimitsForTest) return false;
            IntPtr scm = OpenSCManagerW(null, null, SC_MANAGER_CONNECT);
            if (scm == IntPtr.Zero) throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
            try
            {
                IntPtr svc = OpenServiceW(scm, name, SERVICE_DELETE);
                if (svc == IntPtr.Zero)
                {
                    int error = Marshal.GetLastWin32Error();
                    if (error != ERROR_SERVICE_DOES_NOT_EXIST) throw new System.ComponentModel.Win32Exception(error);
                    Registry.LocalMachine.DeleteSubKeyTree(ServicesRoot + @"\" + name, throwOnMissingSubKey: false);
                    log($"Deleted the {name} service's leftover key.");
                    return false;
                }
                try
                {
                    if (!DeleteService(svc))
                    {
                        int error = Marshal.GetLastWin32Error();
                        if (error != ERROR_SERVICE_MARKED_FOR_DELETE) throw new System.ComponentModel.Win32Exception(error);
                    }
                }
                finally { CloseServiceHandle(svc); }
            }
            finally { CloseServiceHandle(scm); }

            // The Service Control Manager deletes a stopped service once the
            // last handle closes, and marks a running one.
            bool gone = WaitForCondition(() =>
            {
                using var k = Registry.LocalMachine.OpenSubKey(ServicesRoot + @"\" + name);
                return k == null;
            }, 2000, 100);
            log(gone ? $"Deleted the {name} service." : $"The {name} service is deleted when Windows next starts.");
            return !gone;
        }

        /// <summary>Whether a service's key is still there and marked for
        /// deletion, the DeleteFlag the Service Control Manager writes.</summary>
        internal static bool IsServiceMarkedForDelete(string name)
        {
            try
            {
                using var k = Registry.LocalMachine.OpenSubKey(ServicesRoot + @"\" + name);
                return k?.GetValue("DeleteFlag") is int flag && flag != 0;
            }
            catch { return false; }
        }

        /// <summary>Deletes a driver binary an INF copied under
        /// System32\drivers. One still loaded cannot be deleted, so Windows
        /// deletes it when it next starts (MoveFileEx,
        /// MOVEFILE_DELAY_UNTIL_REBOOT): true then.</summary>
        internal static bool DeleteDriverFile(string path, Action<string> log)
        {
            if (OffLimitsForTest) return false;
            try
            {
                File.Delete(path);
                log("Deleted " + path + ".");
                return false;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (!MoveFileEx(path, null, MOVEFILE_DELAY_UNTIL_REBOOT))
                    throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
                log(path + " is deleted when Windows next starts.");
                return true;
            }
        }

        /// <summary>Removes PadForge's signing certificate from the three
        /// machine stores <see cref="EnsureSigningCertificate"/> adds it to,
        /// with its private key. Only for a PC with no PadForge package left
        /// that it signs: Windows checks a package's signer whenever it
        /// installs the package on a device.</summary>
        internal static void RemoveSigningCertificate(Action<string> log)
        {
            if (OffLimitsForTest) return;
            foreach (var name in new[] { StoreName.My, StoreName.Root, StoreName.TrustedPublisher })
            {
                using var store = new X509Store(name, StoreLocation.LocalMachine);
                store.Open(OpenFlags.ReadWrite | OpenFlags.OpenExistingOnly);
                var all = store.Certificates;
                try
                {
                    foreach (var c in all.Find(X509FindType.FindBySubjectDistinguishedName, Ds3CertSubject, false))
                    {
                        using (c)
                        {
                            if (name == StoreName.My && c.HasPrivateKey) DeletePrivateKey(c, log);
                            store.Remove(c);
                        }
                    }
                }
                finally { CloseAll(all); }
            }
            log("Removed PadForge's driver signing certificate.");
        }

        /// <summary>Deletes the certificate's private key from the machine
        /// key store, where <see cref="EnsureSigningCertificate"/> persisted
        /// it. A key that cannot be deleted is logged and left.</summary>
        private static void DeletePrivateKey(X509Certificate2 certificate, Action<string> log)
        {
            try
            {
                using RSA rsa = certificate.GetRSAPrivateKey();
                switch (rsa)
                {
                    case RSACng cng:
                        cng.Key.Delete();
                        break;
                    case RSACryptoServiceProvider csp:
                        csp.PersistKeyInCsp = false;
                        csp.Clear();
                        break;
                }
            }
            catch (Exception ex) { log("Could not delete the certificate's private key: " + ex.Message); }
        }

        private const uint SC_MANAGER_CONNECT = 0x0001, SERVICE_DELETE = 0x10000, MOVEFILE_DELAY_UNTIL_REBOOT = 0x4;
        private const int ERROR_SERVICE_DOES_NOT_EXIST = 1060, ERROR_SERVICE_MARKED_FOR_DELETE = 1072;

        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern IntPtr OpenSCManagerW(string machineName, string databaseName, uint access);
        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern IntPtr OpenServiceW(IntPtr scManager, string serviceName, uint access);
        [DllImport("advapi32.dll", SetLastError = true)] private static extern bool DeleteService(IntPtr service);
        [DllImport("advapi32.dll", SetLastError = true)] private static extern bool CloseServiceHandle(IntPtr handle);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern bool MoveFileEx(string existing, string replacement, uint flags);

        // ── P/Invoke ──────────────────────────────────────────────────────────────

        private static readonly IntPtr INVALID_HANDLE = new IntPtr(-1);
        private const uint GENERIC_READ = 0x80000000, GENERIC_WRITE = 0x40000000, FILE_SHARE_RW = 3, OPEN_EXISTING = 3;
        private const uint FILE_FLAG_NO_BUFFERING = 0x20000000, FILE_FLAG_WRITE_THROUGH = 0x80000000;
        private const uint TOKEN_ADJUST_PRIVILEGES = 0x20, TOKEN_QUERY = 0x8, SE_PRIVILEGE_ENABLED = 0x2;
        private static readonly UIntPtr HKLM = unchecked((UIntPtr)0x80000002u);
        private const int REG_OPTION_BACKUP_RESTORE = 0x04, REG_BINARY = 3, REG_DWORD = 4, KEY_READ = 0x20019, KEY_WRITE = 0x20006;
        private const int SE_REGISTRY_KEY = 4, OWNER_SECURITY_INFORMATION = 0x1;

        [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)] private static extern int RegCreateKeyEx(UIntPtr hKey, string subKey, int reserved, string cls, int options, int sam, IntPtr sa, out IntPtr res, out int disp);
        [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)] private static extern int RegSetValueEx(IntPtr hKey, string name, int reserved, int type, byte[] data, int cb);
        [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)] private static extern int RegQueryValueEx(IntPtr hKey, string name, IntPtr reserved, out int type, byte[] data, ref int cb);
        [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)] private static extern int RegDeleteValue(IntPtr hKey, string name);
        [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)] private static extern int RegDeleteKey(UIntPtr hKey, string subKey);
        [DllImport("advapi32.dll", SetLastError = true)] private static extern int RegCloseKey(IntPtr hKey);
        [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)] private static extern int SetNamedSecurityInfo(string name, int objType, int secInfo, IntPtr owner, IntPtr group, IntPtr dacl, IntPtr sacl);
        [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)] private static extern bool ConvertStringSidToSid(string s, out IntPtr sid);
        [DllImport("kernel32.dll")] private static extern IntPtr LocalFree(IntPtr p);

        [StructLayout(LayoutKind.Sequential)] private struct BLUETOOTH_FIND_RADIO_PARAMS { public uint dwSize; }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct BLUETOOTH_LOCAL_SERVICE_INFO
        {
            public int Enabled;
            public ulong btAddr;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string szName;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string szDeviceClass;
        }

        [StructLayout(LayoutKind.Sequential)] private struct LUID { public uint LowPart; public int HighPart; }
        [StructLayout(LayoutKind.Sequential)]
        private struct TOKEN_PRIVILEGES { public uint PrivilegeCount; public LUID Luid; public uint Attributes; }

        [DllImport("bthprops.cpl", SetLastError = true)] private static extern IntPtr BluetoothFindFirstRadio(ref BLUETOOTH_FIND_RADIO_PARAMS p, out IntPtr phRadio);
        [DllImport("bthprops.cpl", SetLastError = true)] private static extern bool BluetoothFindRadioClose(IntPtr hFind);
        [DllImport("bthprops.cpl", SetLastError = true)] private static extern uint BluetoothSetLocalServiceInfo(IntPtr hRadio, ref Guid pClassGuid, uint ulInstance, ref BLUETOOTH_LOCAL_SERVICE_INFO info);

        [DllImport("advapi32.dll", SetLastError = true)] private static extern bool OpenProcessToken(IntPtr h, uint access, out IntPtr tok);
        [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)] private static extern bool LookupPrivilegeValue(string sys, string name, out LUID luid);
        [DllImport("advapi32.dll", SetLastError = true)] private static extern bool AdjustTokenPrivileges(IntPtr tok, bool disableAll, ref TOKEN_PRIVILEGES newState, uint len, IntPtr prev, IntPtr prevLen);
        [DllImport("kernel32.dll")] private static extern IntPtr GetCurrentProcess();

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern IntPtr CreateFile(string n, uint a, uint s, IntPtr sa, uint d, uint f, IntPtr t);
        [DllImport("kernel32.dll", SetLastError = true)] private static extern bool CloseHandle(IntPtr h);
        [DllImport("kernel32.dll", SetLastError = true)] private static extern bool DeviceIoControl(IntPtr h, uint code, byte[] inb, int inl, byte[] outb, int outl, out int ret, IntPtr ov);
    }
}
