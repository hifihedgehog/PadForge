using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows.Input;
using System.Windows.Interop;
using PadForge.Common.Input.Peripherals;
using PadForge.ViewModels;
using PadForge.Views;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>
    /// Map Key Lights (#557): the names learned per device model, how a map
    /// takes them, the probe that lights one light ahead of every claim,
    /// and the dialog's walk over the key lights.
    /// </summary>
    [Collection("PeripheralOutputStatics")]
    public sealed class MapKeyLightsTests : IDisposable
    {
        private const string Product = "lamparray:1234:0001:1:5";
        private static readonly Guid Row = new("00000000-0000-0000-0000-00000000557a");
        private static readonly OutputPath Path = new(OutputFamily.LampArrayUnit, "board");

        public MapKeyLightsTests()
        {
            PeripheralOutputs.ResetForTest();
            PeripheralLightMaps.ResetForTest();
            LearnedKeyMaps.ResetForTest();
        }

        public void Dispose()
        {
            PeripheralOutputs.ResetForTest();
            PeripheralLightMaps.ResetForTest();
            LearnedKeyMaps.ResetForTest();
        }

        private static LightMap Board(string product = Product) => new(new[]
        {
            new LightInfo(0, LightKind.Key, 0x29, LightKeySource.Device),   // Esc
            new LightInfo(1, LightKind.Key, 0, LightKeySource.None),
            new LightInfo(2, LightKind.Key, 0, LightKeySource.None),
            new LightInfo(3, LightKind.Edge, 0, LightKeySource.None),
            new LightInfo(4, LightKind.Key, 0, LightKeySource.None),
        }) { Product = product };

        // ── The names ──

        [Fact]
        public void ALearnedNameNamesAKeyLight_AndOnlyAKeyLight()
        {
            var map = Board();
            Assert.Same(map, LearnedKeyMaps.Apply(map));

            LearnedKeyMaps.Set(Product, 1, 0x04);
            LearnedKeyMaps.Set(Product, 3, 0x05);
            var named = LearnedKeyMaps.Apply(map);
            Assert.NotSame(map, named);
            Assert.Equal(0x04, named.Lights[1].Usage);
            Assert.Equal(LightKeySource.Learned, named.Lights[1].KeySource);
            // The edge light has no key to name.
            Assert.Equal(LightKind.Edge, named.Lights[3].Kind);
            Assert.Equal(0, named.Lights[3].Usage);
            Assert.Equal(Product, named.Product);
            Assert.Equal(new[] { 1 }, named.IndexesOf(0x04));

            // Another model takes none of them.
            Assert.Equal(0, LearnedKeyMaps.Apply(Board("lamparray:1234:0002:1:5")).Lights[1].Usage);
        }

        [Fact]
        public void NamingAKeyAgainMovesIt_AndForgettingTakesItAway()
        {
            LearnedKeyMaps.Set(Product, 1, 0x04);
            LearnedKeyMaps.Set(Product, 2, 0x04, moveFromOthers: true);
            Assert.Equal(new Dictionary<int, ushort> { [2] = 0x04 }, LearnedKeyMaps.For(Product));
            LearnedKeyMaps.Set(Product, 2, 0);
            Assert.Empty(LearnedKeyMaps.For(Product));
            Assert.Empty(LearnedKeyMaps.SaveRegistry());
        }

        [Fact]
        public void TheNamesSaveAsText_AndLoadBack()
        {
            int changes = 0;
            void Count(object s, EventArgs e) => changes++;
            LearnedKeyMaps.Changed += Count;
            try
            {
                LearnedKeyMaps.Replace(Product, new Dictionary<int, ushort> { [12] = 0x1A, [3] = 0x04, [7] = 0 });
                Assert.Equal(1, changes);
                var saved = LearnedKeyMaps.SaveRegistry();
                Assert.Equal(new[] { (Product, "3=04,12=1A") }, saved);

                LearnedKeyMaps.LoadRegistry(new[] { ("other", "1=05, x=1, 2=, 3=0, 4=ZZ"), (Product, "5=06") });
                Assert.Equal(new Dictionary<int, ushort> { [1] = 0x05 }, LearnedKeyMaps.For("other"));
                Assert.Equal(new Dictionary<int, ushort> { [5] = 0x06 }, LearnedKeyMaps.For(Product));
                Assert.Equal(2, changes);
            }
            finally
            {
                LearnedKeyMaps.Changed -= Count;
            }
        }

        // ── The probe ──

        [Fact]
        public void TheProbeComesBeforeEveryClaim_OnALinkedPathOnly()
        {
            var frame = new KeyFrame(null, null, new Dictionary<int, int> { [2] = 0xFFFFFF }, 0);
            PeripheralOutputs.SetProbe(Path, frame);
            // No row links the path: nothing lights it.
            Assert.False(PeripheralOutputs.TryResolveColor(Path, out _));

            PeripheralOutputs.PublishLinks(new LinkTable(new[] { new DeviceLinks { Device = Row, Lighting = new[] { Path } } }));
            PeripheralOutputs.SetRunning(true);
            PeripheralOutputs.SetLighting(Row, slot: 0, player: 1, 1, 2, 3);
            Assert.True(PeripheralOutputs.TryResolveColor(Path, out int rgb, out var ruler));
            Assert.Equal(0, rgb);
            Assert.Same(frame, ruler.Keys);

            int version = PeripheralOutputs.LightingVersion;
            PeripheralOutputs.SetProbe(Path, new KeyFrame(null, null, new Dictionary<int, int> { [2] = 0xFFFFFF }, 0));
            Assert.Equal(version, PeripheralOutputs.LightingVersion);

            PeripheralOutputs.SetProbe(Path, null);
            Assert.True(PeripheralOutputs.LightingVersion > version);
            Assert.True(PeripheralOutputs.TryResolveColor(Path, out rgb, out ruler));
            Assert.Equal(0x010203, rgb);
            Assert.Null(ruler.Keys);
        }

        // ── The dialog's walk ──

        private MapKeyLightsViewModel Dialog()
        {
            PeripheralOutputs.PublishLinks(new LinkTable(new[] { new DeviceLinks { Device = Row, Lighting = new[] { Path } } }));
            PeripheralLightMaps.Publish(Path, Board());
            return new MapKeyLightsViewModel(Path, "Bench");
        }

        private static int Lit()
        {
            Assert.True(PeripheralOutputs.TryResolveColor(Path, out _, out var ruler));
            return Assert.Single(ruler.Keys.Lights).Key;
        }

        /// <summary>The dialog draws the progress line's two numbers in a
        /// face of their own, so the line comes in five parts that make the
        /// sentence, and the parts follow each name learned (#574).</summary>
        [Fact]
        public void TheProgressLineComesInPartsAroundItsNumbers()
        {
            using var vm = Dialog();
            // One of the four key lights has a name, Esc.
            Assert.Equal("1", vm.ProgressFirst);
            Assert.Equal("4", vm.ProgressSecond);
            Assert.Equal(vm.Progress, vm.ProgressLead + vm.ProgressFirst + vm.ProgressMiddle + vm.ProgressSecond + vm.ProgressTail);

            var raised = new List<string>();
            vm.PropertyChanged += (_, e) => raised.Add(e.PropertyName);
            vm.Start();
            vm.Name(0x04);
            Assert.Equal("2", vm.ProgressFirst);
            Assert.Equal(vm.Progress, vm.ProgressLead + vm.ProgressFirst + vm.ProgressMiddle + vm.ProgressSecond + vm.ProgressTail);
            foreach (string part in new[] { nameof(vm.Progress), nameof(vm.ProgressLead), nameof(vm.ProgressFirst), nameof(vm.ProgressMiddle), nameof(vm.ProgressSecond), nameof(vm.ProgressTail) })
                Assert.Contains(part, raised);
        }

        [Fact]
        public void TheWalkLightsEachUnnamedKey_AndAPressNamesIt()
        {
            using var vm = Dialog();
            Assert.True(vm.CanLearn);
            Assert.False(vm.IsListening);

            vm.Start();
            Assert.True(vm.IsListening);
            Assert.Equal(1, Lit());

            vm.Name(0x04);
            Assert.Equal(new Dictionary<int, ushort> { [1] = 0x04 }, LearnedKeyMaps.For(Product));
            Assert.Equal(2, Lit());

            vm.Skip();
            Assert.Equal(4, Lit());
            vm.Back();
            Assert.Equal(2, Lit());

            vm.Name(0x05);
            vm.Name(0x06);
            // Every key light named: the walk ends and the probe with it.
            Assert.False(vm.IsListening);
            Assert.False(PeripheralOutputs.TryResolveColor(Path, out _));
            Assert.Equal(new Dictionary<int, ushort> { [1] = 0x04, [2] = 0x05, [4] = 0x06 }, LearnedKeyMaps.For(Product));
        }

        /// <summary>The picture hands over what is selected, the light lit now,
        /// then what a drag covered. A drag asks about the first key it covered,
        /// and one that covered no key asks about nothing.</summary>
        [Fact]
        public void ADragAsksAboutTheFirstKeyItCovered_AndADragOverNoKeyAsksNothing()
        {
            using var vm = Dialog();
            IKeyLightsSource source = vm;
            source.SetSelection(Array.Empty<int>());
            Assert.False(vm.IsListening);

            vm.Start();
            Assert.Equal(1, Lit());
            source.SetSelection(source.Selection.Concat(new[] { 4 }));
            Assert.Equal(4, Lit());
            source.SetSelection(source.Selection);
            Assert.Equal(4, Lit());
        }

        /// <summary>Ctrl+Tab stops by the keyboard, and Alt+Tab leaves the
        /// window. The Ctrl, Shift or Alt held for it names no light, and the
        /// lights of those keys keep their names. On its own such a key names
        /// its light as it is let go, or ahead of the next key.</summary>
        [Fact]
        public void CtrlTabStops_AndNamesNothing()
        {
            Dialog().Dispose();
            var names = new Dictionary<int, ushort> { [2] = 0xE1, [4] = 0xE0 };
            LearnedKeyMaps.Replace(Product, names);
            PeripheralLightMaps.Publish(Path, LearnedKeyMaps.Apply(Board()));
            DialogTestHost.Run(() =>
            {
                var dialog = new MapKeyLightsDialog(Path, "Bench");
                var vm = (MapKeyLightsViewModel)dialog.DataContext;
                using var source = new HwndSource(new HwndSourceParameters("keys") { WindowStyle = 0, ParentWindow = new IntPtr(-3) });
                var held = new byte[256];
                void Send(Key key, int vk, int scan, bool down)
                {
                    // Keyboard.Modifiers is this thread's key table, which
                    // this writes and nothing else reads.
                    held[vk] = held[KeyInterop.VirtualKeyFromKey(key)] = (byte)(down ? 0x80 : 0);
                    Assert.True(SetKeyboardState(held));
                    CurrentMessage.SetValue(null, new MSG { message = down ? 0x0100 : 0x0101, wParam = vk, lParam = (scan << 16) | 1 });
                    dialog.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, key) { RoutedEvent = down ? Keyboard.PreviewKeyDownEvent : Keyboard.PreviewKeyUpEvent });
                }
                try
                {
                    foreach (bool shift in new[] { false, true })
                    {
                        vm.Start();
                        Assert.Equal(1, Lit());
                        Send(Key.LeftCtrl, 0x11, 0x1D, down: true);
                        if (shift) Send(Key.LeftShift, 0x10, 0x2A, down: true);
                        Send(Key.Tab, 0x09, 0x0F, down: true);
                        Assert.False(vm.IsListening);
                        Send(Key.Tab, 0x09, 0x0F, down: false);
                        if (shift) Send(Key.LeftShift, 0x10, 0x2A, down: false);
                        Send(Key.LeftCtrl, 0x11, 0x1D, down: false);
                        Assert.Equal(names, LearnedKeyMaps.For(Product));
                    }

                    vm.Start();
                    Send(Key.LeftAlt, 0x12, 0x38, down: true);
                    typeof(System.Windows.Window).GetMethod("OnDeactivated", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(dialog, new object[] { EventArgs.Empty });
                    Send(Key.LeftAlt, 0x12, 0x38, down: false);
                    Assert.Equal(names, LearnedKeyMaps.For(Product));
                    Assert.Equal(1, Lit());

                    LearnedKeyMaps.Replace(Product, null);
                    PeripheralLightMaps.Publish(Path, Board());
                    vm.Start();
                    Send(Key.LeftCtrl, 0x11, 0x1D, down: true);
                    Send(Key.LeftCtrl, 0x11, 0x1D, down: false);
                    Assert.Equal(new Dictionary<int, ushort> { [1] = 0xE0 }, LearnedKeyMaps.For(Product));
                    Assert.Equal(2, Lit());
                    Send(Key.LeftShift, 0x10, 0x2A, down: true);
                    Send(Key.A, 0x41, 0x1E, down: true);
                    Assert.Equal(new Dictionary<int, ushort> { [1] = 0xE0, [2] = 0xE1, [4] = 0x04 }, LearnedKeyMaps.For(Product));
                }
                finally
                {
                    SetKeyboardState(new byte[256]);
                    CurrentMessage.SetValue(null, default(MSG));
                    dialog.Close();
                }
            });
        }

        [DllImport("user32.dll")]
        private static extern bool SetKeyboardState(byte[] keys);

        /// <summary>The key message WPF works on, which it sets for each key a
        /// window takes.</summary>
        private static readonly PropertyInfo CurrentMessage = typeof(ComponentDispatcher)
            .GetProperties(BindingFlags.Static | BindingFlags.NonPublic).Single(p => p.PropertyType == typeof(MSG) && p.CanWrite);

        [Fact]
        public void ClosingTheDialogEndsTheProbe()
        {
            var vm = Dialog();
            vm.Start();
            Assert.True(PeripheralOutputs.TryResolveColor(Path, out _));
            vm.Dispose();
            Assert.False(PeripheralOutputs.TryResolveColor(Path, out _));
        }

        [Fact]
        public void OneScanCodeForTwoKeys_TakesTheOneTheDeviceDoesNotNameElsewhere()
        {
            PeripheralOutputs.PublishLinks(new LinkTable(new[] { new DeviceLinks { Device = Row, Lighting = new[] { Path } } }));
            var iso = new LightMap(new[]
            {
                new LightInfo(0, LightKind.Key, 0x31, LightKeySource.Device),
                new LightInfo(1, LightKind.Key, 0, LightKeySource.None),
            }) { Product = Product };
            PeripheralLightMaps.Publish(Path, iso);
            using var vm = new MapKeyLightsViewModel(Path, "Bench");
            Assert.Equal(0x32, vm.Choose(new ushort[] { 0x31, 0x32 }));
            Assert.Equal(0x28, vm.Choose(new ushort[] { 0x28 }));
            Assert.Equal(0, vm.Choose(Array.Empty<ushort>()));
        }

        [Fact]
        public void AMapWithNoModelOrNoKeys_CannotBeLearned()
        {
            PeripheralOutputs.PublishLinks(new LinkTable(new[] { new DeviceLinks { Device = Row, Lighting = new[] { Path } } }));
            PeripheralLightMaps.Publish(Path, Board(product: null));
            using (var vm = new MapKeyLightsViewModel(Path, "Bench"))
            {
                Assert.False(vm.CanLearn);
                vm.Start();
                vm.Name(0x04);
                Assert.Empty(LearnedKeyMaps.SaveRegistry());
            }

            PeripheralLightMaps.Publish(Path, new LightMap(new[]
            {
                new LightInfo(0, LightKind.Zone, 0, LightKeySource.None) { Zone = 1 },
                new LightInfo(1, LightKind.Zone, 0, LightKeySource.None) { Zone = 2 },
            }) { Product = Product });
            using var zones = new MapKeyLightsViewModel(Path, "Bench");
            Assert.False(zones.CanLearn);
        }
    }
}
