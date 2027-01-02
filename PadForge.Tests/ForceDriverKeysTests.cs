using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using HIDMaestro;
using Microsoft.Win32;
using PadForge.Common.Input;
using PadForge.Engine;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>
    /// The force feedback driver games get for a virtual controller with the
    /// ids of a wheel whose maker registered one (<see cref="ForceDriverKeys"/>).
    /// PadForge 7.1.1 with Logitech's software installed: a virtual G27 got no
    /// force of a game, while a virtual G25 and G29 did.
    ///
    /// <para>Every hive is a key of the test's own: the machine's, that of the
    /// user at the desktop, and that of the administrator whose password started
    /// PadForge. <see cref="OpenedByAGame"/> is what dinput8.dll does at every
    /// open, measured with its own function: each key and value of the machine's
    /// that the user's lacks is copied, what is there stays, and the copy ends at
    /// a volatile key it cannot add to.</para>
    /// </summary>
    public sealed class ForceDriverKeysTests : IDisposable
    {
        private const string Makers = "{0F27A000-0000-4000-8000-0000000000AA}";
        private const string Constant = "{13541C20-8E33-11D0-9AD0-00A0C9A06E35}";
        private const string MakersOwnEffect = "{0F27C0DE-0000-4000-8000-000000000001}";
        private const string G27 = ForceDriverKeys.OemPath + @"\VID_046D&PID_C29B";
        private const string Force = G27 + @"\" + ForceDriverKeys.ForceKey;

        private readonly string _root = @"Software\PadForgeTests\ForceDriverKeys-" + Guid.NewGuid().ToString("N");
        private const string AtTheDesktop = "S-1-5-21-1-2-3-1001", Administrator = "S-1-5-21-1-2-3-500";
        private readonly RegistryKey _users, _user, _own, _machine;
        private string _shellUser = AtTheDesktop;
        private bool? _realOneNeedsIt = false;
        private int _asked;

        public ForceDriverKeysTests()
        {
            _users = Registry.CurrentUser.CreateSubKey(_root + @"\users", writable: true);
            _user = _users.CreateSubKey(AtTheDesktop, writable: true);
            _own = _users.CreateSubKey(Administrator, writable: true);
            _machine = Registry.CurrentUser.CreateSubKey(_root + @"\machine", writable: true);
        }

        public void Dispose()
        {
            foreach (var hive in new[] { _users, _user, _own, _machine }) hive.Dispose();
            Registry.CurrentUser.DeleteSubKeyTree(_root, throwOnMissingSubKey: false);
        }

        private ForceDriverKeys Keys() => new(() => _shellUser, _users, _own, _machine, (_, _) => { Interlocked.Increment(ref _asked); return _realOneNeedsIt; });

        /// <summary>What Logitech's software leaves for a wheel that was connected.</summary>
        private static void RegisterMakersDriver(RegistryKey hive, string driverClass = Makers)
        {
            using (RegistryKey type = hive.CreateSubKey(G27)) type.SetValue("OEMName", "Logitech G27 Racing Wheel USB");
            using (RegistryKey force = hive.CreateSubKey(Force))
            {
                force.SetValue("CLSID", driverClass);
                force.SetValue("Attributes", Enumerable.Repeat((byte)7, 12).ToArray());
            }
            foreach (string effect in new[] { Constant, MakersOwnEffect })
                using (RegistryKey key = hive.CreateSubKey(Force + @"\Effects\" + effect))
                    key.SetValue("Attributes", Enumerable.Repeat((byte)0xAA, 20).ToArray());
        }

        private void OpenedByAGame()
        {
            using RegistryKey from = _machine.OpenSubKey(G27);
            if (from == null) return;
            using RegistryKey to = _user.CreateSubKey(G27);
            CopyMissing(from, to);
        }

        private static bool CopyMissing(RegistryKey from, RegistryKey to)
        {
            foreach (string name in from.GetSubKeyNames())
            {
                RegistryKey target;
                try { target = to.CreateSubKey(name); }
                catch (IOException) { return false; }
                using (target)
                using (RegistryKey source = from.OpenSubKey(name))
                    if (!CopyMissing(source, target)) return false;
            }
            foreach (string name in from.GetValueNames())
                if (!to.GetValueNames().Contains(name)) to.SetValue(name, from.GetValue(name), from.GetValueKind(name));
            return true;
        }

        private string DriverOfGames() { using RegistryKey force = _user.OpenSubKey(Force); return force?.GetValue("CLSID") as string; }

        private string EffectId(string effect) { using RegistryKey key = _user.OpenSubKey(Force + @"\Effects\" + effect); return key?.GetValue("Attributes") is byte[] b ? Convert.ToHexString(b) : null; }

        /// <summary>All of a hive's joystick types, one line for each key and value.</summary>
        private static List<string> Everything(RegistryKey hive)
        {
            var all = new List<string>();
            void Walk(RegistryKey key, string path)
            {
                foreach (string name in key.GetValueNames().OrderBy(n => n, StringComparer.Ordinal))
                    all.Add(path + "|" + name + "=" + (key.GetValue(name) is byte[] b ? Convert.ToHexString(b) : key.GetValue(name)));
                foreach (string name in key.GetSubKeyNames().OrderBy(n => n, StringComparer.Ordinal))
                {
                    all.Add(path + "\\" + name);
                    using RegistryKey sub = key.OpenSubKey(name);
                    Walk(sub, path + "\\" + name);
                }
            }
            using RegistryKey oem = hive.OpenSubKey(ForceDriverKeys.OemPath);
            if (oem != null) Walk(oem, "");
            return all;
        }

        [Fact]
        public void WithoutTheRepairAGameGetsTheMakersDriver()
        {
            RegisterMakersDriver(_machine);
            OpenedByAGame();
            Assert.Equal(Makers, DriverOfGames());
        }

        [Fact]
        public void AGameGetsWindowsDriverWhileTheVirtualControllerIsOn()
        {
            RegisterMakersDriver(_machine);
            var machine = Everything(_machine);
            var keys = Keys();
            var pad = new object();
            keys.Hold(pad, 0x046D, 0xC29B);

            OpenedByAGame();
            Assert.Equal(ForceDriverKeys.WindowsClass, DriverOfGames());
            // The very bytes pid.dll wrote for PadForge's force feedback block on Windows 11.
            Assert.Equal("26000F0001860000FD030000FD03000020000000", EffectId(Constant));
            Assert.Equal("40000F0004C80000650300006503000020000000", EffectId("{13541C27-8E33-11D0-9AD0-00A0C9A06E35}"));
            Assert.Equal(11, ForceDriverKeys.Effects.Length);
            using (RegistryKey force = _user.OpenSubKey(Force))
            {
                Assert.Equal("0000000040420F0040420F00", Convert.ToHexString((byte[])force.GetValue("Attributes")));
                // With any other value pid.dll wants to make the effects anew, and the game's force is refused.
                Assert.Equal("00080000", Convert.ToHexString((byte[])force.GetValue("CreatedBy")));
            }
            foreach (var effect in ForceDriverKeys.Effects) Assert.StartsWith(effect.Id.ToString("X8")[6..], EffectId(effect.Guid));
            // One of the maker's own would be offered to the game and refused by Windows' driver.
            Assert.Null(EffectId(MakersOwnEffect));

            keys.Drop(pad);
            OpenedByAGame();
            Assert.Equal(Makers, DriverOfGames());
            Assert.Equal(machine, Everything(_machine));
            Assert.Equal(machine, Everything(_user));
        }

        /// <summary>Someone signed in to a standard account gives an
        /// administrator's password at PadForge's start. PadForge is the
        /// administrator then, and the games are not.</summary>
        [Fact]
        public void TheKeyGoesToTheUserAtTheDesktop_NotToTheAccountPadForgeRunsAs()
        {
            RegisterMakersDriver(_machine);
            var keys = Keys();
            keys.Hold(this, 0x046D, 0xC29B);
            OpenedByAGame();
            Assert.Equal(ForceDriverKeys.WindowsClass, DriverOfGames());
            Assert.Empty(Everything(_own));

            // The start after a run that crashed.
            Assert.Equal(1, Keys().TakeAwayLeftovers());
            OpenedByAGame();
            Assert.Equal(Makers, DriverOfGames());
            keys.Drop(this);

            keys.Hold(this, 0x046D, 0xC29B);
            Assert.Equal(ForceDriverKeys.WindowsClass, DriverOfGames());
            keys.Drop(this);
            OpenedByAGame();
            Assert.Equal(Makers, DriverOfGames());
            Assert.Empty(Everything(_own));
        }

        /// <summary>Windows shows no desktop yet, or its user's hive is not
        /// loaded.</summary>
        [Theory]
        [InlineData(null)]
        [InlineData("S-1-5-21-1-2-3-1002")]
        public void WithoutAUserAtTheDesktopTheKeyGoesToPadForgesOwn(string shellUser)
        {
            _shellUser = shellUser;
            RegisterMakersDriver(_machine);
            var keys = Keys();
            keys.Hold(this, 0x046D, 0xC29B);
            Assert.NotEmpty(Everything(_own));
            Assert.Empty(Everything(_user));
            keys.Drop(this);
            Assert.Empty(Everything(_own));
        }

        /// <summary>The desktop comes while a key stands in PadForge's own
        /// hive. Every key is taken from the hive it was written to, and the
        /// next one goes to the user at the desktop.</summary>
        [Fact]
        public void ADesktopThatComesLaterGetsTheNextKey()
        {
            RegisterMakersDriver(_machine);
            using (RegistryKey g25 = _machine.CreateSubKey(ForceDriverKeys.OemPath + @"\VID_046D&PID_C299\" + ForceDriverKeys.ForceKey)) g25.SetValue("CLSID", Makers);
            _shellUser = null;
            var keys = Keys();
            object first = new(), second = new();
            keys.Hold(first, 0x046D, 0xC29B);
            _shellUser = AtTheDesktop;
            keys.Hold(second, 0x046D, 0xC299);
            keys.Drop(first);
            keys.Drop(second);
            Assert.Empty(Everything(_own));
            Assert.Empty(Everything(_user));

            keys.Hold(first, 0x046D, 0xC29B);
            Assert.Equal(ForceDriverKeys.WindowsClass, DriverOfGames());
            Assert.Empty(Everything(_own));
        }

        [Fact]
        public void TheUsersOwnKeyComesBackAsItWas()
        {
            RegisterMakersDriver(_machine);
            RegisterMakersDriver(_user);
            using (RegistryKey force = _user.CreateSubKey(Force)) force.SetValue("SetByTheUser", "kept");
            var before = Everything(_user);
            var keys = Keys();
            keys.Hold(this, 0x046D, 0xC29B);
            OpenedByAGame();
            Assert.Equal(ForceDriverKeys.WindowsClass, DriverOfGames());
            keys.Drop(this);
            Assert.Equal(before, Everything(_user));
        }

        /// <summary>The G25 and the G29 of the report.</summary>
        [Fact]
        public void WhereNoMakerRegisteredADriverNothingIsWritten()
        {
            using (RegistryKey type = _machine.CreateSubKey(ForceDriverKeys.OemPath + @"\VID_046D&PID_C299")) type.SetValue("OEMName", "G25 Racing Wheel");
            RegisterMakersDriver(_machine, ForceDriverKeys.WindowsClass);
            var keys = Keys();
            keys.Hold(new object(), 0x046D, 0xC299);
            keys.Hold(new object(), 0x046D, 0xC29B);
            Assert.Empty(Everything(_user));
        }

        [Fact]
        public void TheKeyGoesWithTheLastControllerOfItsIds()
        {
            RegisterMakersDriver(_machine);
            var keys = Keys();
            object first = new(), second = new();
            keys.Hold(first, 0x046D, 0xC29B);
            keys.Hold(second, 0x046D, 0xC29B);
            keys.Drop(first);
            Assert.Equal(ForceDriverKeys.WindowsClass, DriverOfGames());
            keys.Drop(second);
            Assert.Empty(Everything(_user));
        }

        /// <summary>A real wheel with the same ids goes by the same key.</summary>
        [Fact]
        public void ARealWheelThatNeedsItsDriverKeepsIt()
        {
            RegisterMakersDriver(_machine);
            var keys = Keys();
            _realOneNeedsIt = true;
            keys.Hold(this, 0x046D, 0xC29B);
            Assert.Empty(Everything(_user));

            // Hidden from games now.
            _realOneNeedsIt = false;
            keys.LookNow();
            Assert.Equal(ForceDriverKeys.WindowsClass, DriverOfGames());

            // HidHide does not answer: the key stays, and none is written.
            _realOneNeedsIt = null;
            keys.LookNow();
            Assert.Equal(ForceDriverKeys.WindowsClass, DriverOfGames());

            _realOneNeedsIt = true;
            keys.LookNow();
            Assert.Empty(Everything(_user));

            _realOneNeedsIt = null;
            keys.LookNow();
            Assert.Empty(Everything(_user));
        }

        [Fact]
        public void ThePollingPassStartsOneLookASecond()
        {
            var keys = Keys();
            keys.Look(500);
            Assert.Equal(0, _asked);
            keys.Hold(this, 0x046D, 0xC29B);
            keys.Look(1000);
            keys.Look(1000 + ForceDriverKeys.LookEveryMs - 1);
            Assert.True(SpinWait.SpinUntil(() => Volatile.Read(ref _asked) == 2, 10_000));
            Assert.True(SpinWait.SpinUntil(() => { keys.Look(1000 + ForceDriverKeys.LookEveryMs); return Volatile.Read(ref _asked) == 3; }, 10_000));
            keys.Drop(this);
            keys.Look(1000 + 9 * ForceDriverKeys.LookEveryMs);
            Assert.Equal(3, _asked);
        }

        [Fact]
        public void ADriverRegisteredMeanwhileStays()
        {
            const string another = "{0F27A000-0000-4000-8000-0000000000BB}";
            RegisterMakersDriver(_machine);
            RegisterMakersDriver(_user);
            var keys = Keys();
            keys.Hold(this, 0x046D, 0xC29B);
            using (RegistryKey force = _user.CreateSubKey(Force)) force.SetValue("CLSID", another);
            keys.Drop(this);
            Assert.Equal(another, DriverOfGames());
            Assert.DoesNotContain(Everything(_user), line => line.Contains("PadForge", StringComparison.Ordinal));
        }

        [Fact]
        public void WhatARunThatCrashedLeftIsTakenAwayAtTheNextStart()
        {
            RegisterMakersDriver(_machine);
            RegisterMakersDriver(_user);
            var before = Everything(_user);
            Keys().Hold(this, 0x046D, 0xC29B);
            Assert.NotEqual(before, Everything(_user));

            var next = Keys();
            Assert.Equal(1, next.TakeAwayLeftovers());
            Assert.Equal(before, Everything(_user));
            Assert.Equal(0, next.TakeAwayLeftovers());
        }

        [Fact]
        public void AfterAPowerCutTheRealWheelHasItsDriverWithoutPadForge()
        {
            RegisterMakersDriver(_machine);
            RegisterMakersDriver(_user);
            var before = Everything(_user);
            Keys().Hold(this, 0x046D, 0xC29B);

            // Windows drops a volatile key at sign-out, and no other can stand below it.
            using (RegistryKey force = _user.OpenSubKey(Force, writable: true))
                Assert.Throws<IOException>(() => force.CreateSubKey("Stable"));
            _user.DeleteSubKeyTree(Force);
            Assert.Null(DriverOfGames());
            Assert.Equal(1, Keys().TakeAwayLeftovers());
            Assert.Equal(before, Everything(_user));

            Keys().Hold(this, 0x046D, 0xC29B);
            _user.DeleteSubKeyTree(Force);
            OpenedByAGame();
            Assert.Equal(Makers, DriverOfGames());
            Assert.Equal(1, Keys().TakeAwayLeftovers());
            Assert.Equal(before, Everything(_user));
        }

        [Fact]
        public void ACrashTakesEveryKeyAway()
        {
            RegisterMakersDriver(_machine);
            var keys = Keys();
            object first = new(), second = new();
            keys.Hold(first, 0x046D, 0xC29B);
            keys.Hold(second, 0x046D, 0xC29B);
            keys.LetGo();
            Assert.Empty(Everything(_user));
            keys.LookNow();
            keys.Drop(first);
            Assert.Empty(Everything(_user));
        }

        /// <summary>Windows writes its class for a virtual controller's ids at
        /// the first use. Logitech's software installed later never reached the
        /// user's hive then, and the real wheel had no forces in games.</summary>
        [Fact]
        public void WindowsClassFromBeforeTheMakersDriverDoesNotComeBack()
        {
            RegisterMakersDriver(_user, ForceDriverKeys.WindowsClass);
            RegisterMakersDriver(_machine);
            var keys = Keys();
            keys.Hold(this, 0x046D, 0xC29B);
            Assert.Equal(ForceDriverKeys.WindowsClass, DriverOfGames());
            keys.Drop(this);
            OpenedByAGame();
            Assert.Equal(Makers, DriverOfGames());
        }

        [Fact]
        public void TheControllerHoldsTheKeyFromBeforeItsDeviceIsMadeToAfterItIsGone()
        {
            RegisterMakersDriver(_machine);
            string atCreate = null;
            var vc = Wheel(forces: true, make: () => atCreate = DriverOfGames());
            vc.Connect();
            Assert.Equal(ForceDriverKeys.WindowsClass, atCreate);
            Assert.Equal(ForceDriverKeys.WindowsClass, DriverOfGames());
            vc.Disconnect();
            Assert.Empty(Everything(_user));
        }

        [Fact]
        public void AControllerThatCouldNotBeMadeLeavesNoKey()
        {
            RegisterMakersDriver(_machine);
            Assert.Throws<InvalidOperationException>(() => Wheel(forces: true, make: () => throw new InvalidOperationException()).Connect());
            Assert.Empty(Everything(_user));

            var vc = Wheel(forces: true, make: () => { });
            vc.ControllerMadeSeam = () => throw new InvalidOperationException();
            vc.DisposeControllerSeam = _ => { };
            Assert.Throws<InvalidOperationException>(vc.Connect);
            Assert.Empty(Everything(_user));
        }

        /// <summary>The preset's own report takes no PID forces, as the real wheel's.</summary>
        [Fact]
        public void AWheelWithoutForceFeedbackHoldsNoKey()
        {
            RegisterMakersDriver(_machine);
            var vc = Wheel(forces: false, make: () => { });
            vc.Connect();
            Assert.Empty(Everything(_user));
            vc.Disconnect();
        }

        private HMaestroVirtualController Wheel(bool forces, Action make)
        {
            HMProfile profile = HMaestroProfileCatalog.AllProfiles.First(p => p.Id == "logitech-g27");
            Assert.False(HMaestroVirtualController.DescriptorHasPidFfbBlock(profile.DescriptorHex));
            if (forces)
                // As Step 5 builds the preset with Force Feedback on.
                profile = new HMProfileBuilder().FromProfile(profile)
                    .FromDescriptorBuilder(new HidDescriptorBuilder().Joystick().AddStick("Left", 16).AddButtons(23).AddPidFfbBlock())
                    .Build();
            Assert.Equal(forces, HMaestroVirtualController.DescriptorHasPidFfbBlock(profile.DescriptorHex));
            var shell = (HMContext)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(HMContext));
            return new HMaestroVirtualController(shell, profile, VirtualControllerType.Extended)
            {
                CreateControllerSeam = (_, _) => { make(); return null; },
                SubmitTargetSeam = () => new Nowhere(),
                ForceDriversSeam = Keys(),
            };
        }

        private sealed class Nowhere : IHMaestroSubmitTarget
        {
            public void SubmitState(in HMGamepadState state) { }
            public void SubmitRawReport(ReadOnlySpan<byte> report) { }
            public void SubmitRawExtendedReport(ReadOnlySpan<byte> report) { }
        }
    }
}
