using System.Collections.Generic;
using PadForge.Engine.Menus;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>
    /// The links Open Menu cells make between the menus of a slot (#630,
    /// <see cref="MenuLinks"/>), and a menu closed from outside its own input
    /// (<see cref="MenuEvaluator.Close"/>).
    /// </summary>
    public class MenuLinksTests
    {
        /// <summary>A ring of four cells with no center, on the right stick.
        /// Each link is a cell and the menu it opens.</summary>
        private static MenuDefinitionEntry Menu(int id, params (int Cell, int Target)[] links)
        {
            var def = new MenuDefinitionEntry
            {
                MenuId = id, Kind = MenuKind.Radial, CellCount = 4, HasCenter = false,
                HostDescriptor = "Gamepad RightStick",
            };
            foreach (var (cell, target) in links)
                def.Items.Add(new MenuItemDefinition { Index = cell, OpenMenuId = target });
            return def;
        }

        [Fact]
        public void FindAndTargetOf_ReadByNumber()
        {
            var one = Menu(1, (2, 7));
            var seven = Menu(7);
            var menus = new List<MenuDefinitionEntry> { null, one, seven };
            Assert.Same(seven, MenuLinks.Find(menus, 7));
            Assert.Null(MenuLinks.Find(menus, 3));
            Assert.Null(MenuLinks.Find(null, 7));

            one.Items.Insert(0, null);
            Assert.Equal(7, MenuLinks.TargetOf(one, 2));
            Assert.Equal(0, MenuLinks.TargetOf(one, 1));
            Assert.Equal(0, MenuLinks.TargetOf(one, -1));
            Assert.Equal(0, MenuLinks.TargetOf(null, 2));
        }

        /// <summary>A cell past the menu's shape keeps its data and can never
        /// fire.</summary>
        [Fact]
        public void Opens_CountsOnlyTheCellsTheMenuHas()
        {
            var ring = Menu(1, (0, 7), (5, 8));
            Assert.False(MenuLinks.Opens(ring, 7));
            Assert.False(MenuLinks.Opens(ring, 8));
            ring.HasCenter = true;
            ring.CellCount = 5;
            Assert.True(MenuLinks.Opens(ring, 7));
            Assert.True(MenuLinks.Opens(ring, 8));

            foreach (var kind in new[] { MenuKind.Grid, MenuKind.Hotbar })
            {
                var cells = Menu(1, (0, 7), (3, 8), (4, 9));
                cells.Kind = kind;
                Assert.True(MenuLinks.Opens(cells, 7));
                Assert.True(MenuLinks.Opens(cells, 8));
                Assert.False(MenuLinks.Opens(cells, 9));
            }

            // A keyboard has no cells, and a cell with no menu links to none.
            var keys = Menu(1, (1, 7), (2, 0));
            Assert.False(MenuLinks.Opens(keys, 0));
            Assert.True(MenuLinks.Opens(keys, 7));
            keys.Kind = MenuKind.Keyboard;
            Assert.False(MenuLinks.Opens(keys, 7));
            Assert.False(MenuLinks.Opens(null, 7));
        }

        [Fact]
        public void Leads_FollowsTheLinks_ThroughOtherEnabledMenus()
        {
            var one = Menu(1, (1, 2));
            var two = Menu(2, (1, 3), (2, 2));
            var three = Menu(3);
            var menus = new List<MenuDefinitionEntry> { one, two, three };
            Assert.True(MenuLinks.Leads(menus, one, two));
            Assert.True(MenuLinks.Leads(menus, one, three));
            Assert.False(MenuLinks.Leads(menus, three, one));
            Assert.False(MenuLinks.Leads(menus, one, one));

            two.Enabled = false;
            Assert.True(MenuLinks.Leads(menus, one, two));
            Assert.False(MenuLinks.Leads(menus, one, three));

            // A circle ends, and leads each of its menus to itself.
            two.Enabled = true;
            three.Items.Add(new MenuItemDefinition { Index = 4, OpenMenuId = 1 });
            Assert.True(MenuLinks.Leads(menus, one, one));
            Assert.True(MenuLinks.Leads(menus, three, two));
        }

        [Fact]
        public void WaitsFor_IsTheMenuThatACellOpens_AndTheFirstOfACircleWaitsForNone()
        {
            var one = Menu(1, (1, 2));
            var two = Menu(2);
            Assert.True(MenuLinks.WaitsFor(new[] { one, two }, two, one));
            Assert.True(MenuLinks.WaitsFor(new[] { two, one }, two, one));
            Assert.False(MenuLinks.WaitsFor(new[] { one, two }, one, two));

            // Three in a circle, in every order of the list.
            two.Items.Add(new MenuItemDefinition { Index = 1, OpenMenuId = 3 });
            var three = Menu(3, (1, 1));
            foreach (var menus in new[]
            {
                new[] { one, two, three }, new[] { one, three, two }, new[] { two, one, three },
                new[] { two, three, one }, new[] { three, one, two }, new[] { three, two, one },
            })
            {
                for (int i = 0; i < 3; i++)
                    for (int j = 0; j < 3; j++)
                        if (i != j) Assert.Equal(j < i, MenuLinks.WaitsFor(menus, menus[i], menus[j]));
            }
        }

        /// <summary>A menu in between that does not run now leads nowhere and
        /// holds no push back. Whether the two ends run is the caller's to
        /// ask.</summary>
        [Fact]
        public void AChain_LeadsOnlyThroughMenusThatRun()
        {
            var one = Menu(1, (1, 2));
            var two = Menu(2, (1, 3));
            var three = Menu(3);
            var menus = new[] { one, two, three };
            bool ButTwo(MenuDefinitionEntry menu) => menu != two;
            Assert.True(MenuLinks.Leads(menus, one, three, _ => true));
            Assert.False(MenuLinks.Leads(menus, one, three, ButTwo));
            Assert.True(MenuLinks.Leads(menus, one, two, ButTwo));
            Assert.True(MenuLinks.WaitsFor(menus, three, one, _ => true));
            Assert.False(MenuLinks.WaitsFor(menus, three, one, ButTwo));
            Assert.True(MenuLinks.WaitsFor(menus, two, one, ButTwo));

            // A circle broken in the middle is a chain, and its head keeps the
            // push wherever it stands in the list.
            three.Items.Add(new MenuItemDefinition { Index = 1, OpenMenuId = 1 });
            Assert.False(MenuLinks.WaitsFor(menus, one, three));
            Assert.True(MenuLinks.WaitsFor(menus, one, three, ButTwo));
        }

        [Fact]
        public void SteerAlike_IsTheSameStickPadOrAxes()
        {
            var a = Menu(1);
            var b = Menu(2);
            Assert.True(MenuLinks.SteerAlike(a, b));
            b.HostDescriptor = "Gamepad LeftStick";
            Assert.False(MenuLinks.SteerAlike(a, b));

            // The two halves of a pad are two surfaces, and each is part of the
            // whole one.
            a.HostDescriptor = b.HostDescriptor = "Touchpad 0";
            Assert.True(MenuLinks.SteerAlike(a, b));
            a.HostHalf = 1;
            Assert.True(MenuLinks.SteerAlike(a, b));
            b.HostHalf = 2;
            Assert.False(MenuLinks.SteerAlike(a, b));
            b.HostHalf = 1;
            Assert.True(MenuLinks.SteerAlike(a, b));

            a.HostDescriptor = b.HostDescriptor = "Custom";
            a.HostHalf = b.HostHalf = 0;
            a.CustomXDescriptor = b.CustomXDescriptor = "Axis 5";
            a.CustomYDescriptor = "Axis 6";
            Assert.False(MenuLinks.SteerAlike(a, b));
            b.CustomYDescriptor = "Axis 6";
            Assert.True(MenuLinks.SteerAlike(a, b));

            b.Kind = MenuKind.Keyboard;
            Assert.False(MenuLinks.SteerAlike(a, b));
        }

        /// <summary>A hotbar steers with its host while one of its four
        /// controls still reads it.</summary>
        [Fact]
        public void SteerAlike_AHotbarCounts_WhileAControlReadsTheHost()
        {
            const int three = MenuHotbar.PreviousBit | MenuHotbar.NextBit | MenuHotbar.FireBit;
            var ring = Menu(1);
            var bar = Menu(2);
            ring.HostDescriptor = bar.HostDescriptor = "Gamepad DPad";
            bar.Kind = MenuKind.Hotbar;
            Assert.Equal(MenuHotbar.ShowBit | three, MenuHotbar.HostBits(bar));
            Assert.True(MenuLinks.SteerAlike(ring, bar));

            KeyboardMenuDefaults.SetOpenInput(bar, new KeyboardInput("Button 4"));
            Assert.Equal(three, MenuHotbar.HostBits(bar));
            Assert.True(MenuLinks.SteerAlike(ring, bar));
            bar.HotbarPreviousDescriptor = "Button 5";
            bar.HotbarNextDescriptor = "Button 6";
            Assert.Equal(MenuHotbar.FireBit, MenuHotbar.HostBits(bar));
            Assert.True(MenuLinks.SteerAlike(ring, bar));
            bar.HotbarFireDescriptor = "Button 7";
            Assert.Equal(0, MenuHotbar.HostBits(bar));
            Assert.False(MenuLinks.SteerAlike(ring, bar));
        }

        /// <summary>Two axes have no directions, so a hotbar on them moves by
        /// the inputs recorded for it and shares no push.</summary>
        [Fact]
        public void SteerAlike_AHotbarOnCustomAxes_SteersWithNoHost()
        {
            var ring = Menu(1);
            var bar = Menu(2);
            ring.HostDescriptor = bar.HostDescriptor = "Custom";
            ring.CustomXDescriptor = bar.CustomXDescriptor = "Axis 5";
            ring.CustomYDescriptor = bar.CustomYDescriptor = "Axis 6";
            Assert.True(MenuLinks.SteerAlike(ring, bar));
            bar.Kind = MenuKind.Hotbar;
            Assert.Equal(0, MenuHotbar.HostBits(bar));
            Assert.False(MenuLinks.SteerAlike(ring, bar));
        }

        /// <summary>One press opens two menus when both read the same input and
        /// act on it at the same moment.</summary>
        [Fact]
        public void OpenAlike_IsTheSameInputAtTheSameMoment()
        {
            var a = Menu(1);
            var b = Menu(2);
            void Same(bool alike) =>
                Assert.Equal((alike, alike), (MenuLinks.OpenAlike(a, b), MenuLinks.OpenAlike(b, a)));
            var chord = new KeyboardInput("Button 4", "", "Button 5");
            Same(false);
            KeyboardMenuDefaults.SetOpenInput(a, chord);
            Same(false);
            KeyboardMenuDefaults.SetOpenInput(b, new KeyboardInput("Button 4"));
            Same(false);
            KeyboardMenuDefaults.SetOpenInput(b, chord);
            Same(true);

            a.OpenPress = KeyboardOpenPress.WhileHeld;
            Same(true);
            a.OpenPress = KeyboardOpenPress.Hold;
            Same(false);
            b.OpenPress = KeyboardOpenPress.Hold;
            Same(true);
            b.OpenPressMs = 800;
            Same(false);
            b.OpenPressMs = KeyboardMenuDefaults.DefaultHoldMs;
            Same(true);

            // A hotbar shows as its Show or Hide is pressed, whatever its Opens
            // With says, and may still have it where it was saved before Opens
            // With took it.
            b.Kind = MenuKind.Hotbar;
            Same(false);
            a.OpenPress = KeyboardOpenPress.Press;
            Same(true);
            KeyboardMenuDefaults.SetOpenInput(a, new KeyboardInput("Button 4"));
            KeyboardMenuDefaults.SetOpenInput(b, KeyboardInput.None);
            Same(false);
            b.HotbarShowDescriptor = "Button 4";
            Same(true);
            b.Kind = MenuKind.Keyboard;
            KeyboardMenuDefaults.SetOpenInput(b, new KeyboardInput("Button 4"));
            Same(false);
        }

        [Theory]
        [InlineData(true, "Layer_1", MenuKind.Radial, true)]
        [InlineData(true, "Layer_1", MenuKind.Grid, true)]
        [InlineData(true, "Layer_1", MenuKind.Hotbar, false)]
        [InlineData(false, "Layer_1", MenuKind.Radial, false)]
        [InlineData(true, "", MenuKind.Radial, false)]
        [InlineData(true, null, MenuKind.Radial, false)]
        [InlineData(true, "Base", MenuKind.Radial, false)]
        public void LayerHolds_IsStayOpenOnARealLayer(bool stayOpen, string layer, MenuKind kind, bool holds)
            => Assert.Equal(holds, MenuEvaluator.LayerHolds(
                new MenuDefinitionEntry { LayerHoldsOpen = stayOpen, LayerMask = layer, Kind = kind }));

        // ── A menu closed from outside ───────────────────────────

        [Theory]
        [InlineData(MenuFireType.Click)]
        [InlineData(MenuFireType.ClickRelease)]
        [InlineData(MenuFireType.TouchRelease)]
        [InlineData(MenuFireType.Always)]
        public void Close_CommitsNothing_ThenOrLater(MenuFireType fire)
        {
            var def = Menu(1);
            def.FireType = fire;
            foreach (bool stayOpen in new[] { false, true })
            {
                var st = new MenuRuntimeState();
                void Tick(bool open, long now)
                {
                    if (stayOpen) MenuEvaluator.UpdateLayerEngaged(st, def, open, open, open, false, 1, 0, 1, 0.5, now);
                    else MenuEvaluator.Update(st, def, open, open, 1, 0, 1, 0.5, now);
                }

                Tick(true, 1_000);
                Assert.Equal(2, st.HoveredIndex);
                MenuEvaluator.Close(st, -1, 1_005);
                Assert.Equal(-1, st.HoveredIndex);
                Assert.False(MenuEvaluator.IsItemFired(st, 2, 1_005));
                Tick(false, 1_010);
                Assert.False(MenuEvaluator.IsItemFired(st, 2, 1_010));
            }
        }

        /// <summary>The cell that opened the other menu stays readable as one
        /// commit does, 100 ms, whether its fire type holds it or pulses
        /// it.</summary>
        [Theory]
        [InlineData(MenuFireType.Always)]
        [InlineData(MenuFireType.TouchRelease)]
        public void Close_KeepsTheCellThatFired_ForOneCommit(MenuFireType fire)
        {
            var def = Menu(1);
            def.FireType = fire;
            var st = new MenuRuntimeState();
            MenuEvaluator.Update(st, def, true, false, 1, 0, 1, 0.5, 1_000);
            if (fire == MenuFireType.TouchRelease) MenuEvaluator.Update(st, def, false, false, 0, 0, 0.5, 0.5, 1_000);
            Assert.True(MenuEvaluator.IsItemFired(st, 2, 1_000));

            MenuEvaluator.Close(st, 2, 1_000);
            MenuEvaluator.Update(st, def, false, false, 0, 0, 0.5, 0.5, 1_099);
            Assert.True(MenuEvaluator.IsItemFired(st, 2, 1_099));
            MenuEvaluator.Update(st, def, false, false, 0, 0, 0.5, 0.5, 1_100);
            Assert.False(MenuEvaluator.IsItemFired(st, 2, 1_100));
        }

        /// <summary>A hotbar's pressed cell lets go by its own rule, 33 ms
        /// after the press, and hiding the bar fires no other.</summary>
        [Theory]
        [InlineData(MenuFireType.Click)]
        [InlineData(MenuFireType.ClickRelease)]
        [InlineData(MenuFireType.TouchRelease)]
        public void Close_HidesAHotbar_AndItsPressedCellLetsGo(MenuFireType fire)
        {
            var def = Menu(1, (0, 0), (1, 0), (2, 0), (3, 0));
            def.Kind = MenuKind.Hotbar;
            def.FireType = fire;
            def.HotbarDismissOnFire = false;
            var st = new MenuRuntimeState();
            MenuHotbar.Step(st, def, true, true, false, false, false, 1_000);
            Assert.True(st.HotbarShown);

            // Closed with nothing pressed, no cell fires.
            MenuEvaluator.Close(st, -1, 1_010);
            Assert.False(st.HotbarShown);
            MenuHotbar.Step(st, def, true, false, false, false, false, 1_020);
            Assert.Equal(-1, st.AssertedIndex);
            if (fire != MenuFireType.Click) return;

            // Closed by the cell Fire presses.
            MenuHotbar.Step(st, def, true, true, false, false, false, 1_030);
            MenuHotbar.Step(st, def, true, false, false, false, true, 1_040);
            Assert.Equal(2, st.AssertedIndex);
            MenuEvaluator.Close(st, 2, 1_040);
            Assert.True(MenuEvaluator.IsItemFired(st, 2, 1_040));
            MenuHotbar.Step(st, def, true, false, false, false, false, 1_060);
            Assert.True(MenuEvaluator.IsItemFired(st, 2, 1_060));
            MenuHotbar.Step(st, def, true, false, false, false, false, 1_080);
            Assert.False(MenuEvaluator.IsItemFired(st, 2, 1_080));
        }
    }
}
