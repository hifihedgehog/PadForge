using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Threading;
using PadForge.Common.Input;
using PadForge.Engine;
using PadForge.Engine.Data;
using PadForge.Engine.Menus;
using PadForge.Resources.Strings;
using PadForge.ViewModels;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>
    /// Open Menu in the menu editor (#630): the cell's action with its Menu
    /// box, the numbers a new menu may take, a menu's new name and its removal
    /// wherever another place names it, and the line under an empty Opens With.
    /// A cell and a macro step hold the menu's number, so a rename changes
    /// nothing they save, and a menu that is gone stays picked and marked.
    /// </summary>
    [Collection("SettingsManagerStatics")]
    public class OpenMenuEditorTests : IDisposable
    {
        private const string RightStick = "Gamepad RightStick", LeftStick = "Gamepad LeftStick";

        private readonly MappingSet[] _sets = SettingsManager.SlotMappingSets;

        public OpenMenuEditorTests() => SettingsManager.SlotMappingSets = new MappingSet[InputManager.MaxPads];

        public void Dispose() => SettingsManager.SlotMappingSets = _sets;

        private static MenuDefinitionEntry Menu(int id, string name, string host = RightStick)
            => new() { MenuId = id, Name = name, CellCount = 4, HasCenter = false, HostDescriptor = host };

        /// <summary>A slot's menus, numbered from 1, and the editor of the
        /// first of them.</summary>
        private static (MenuEditorItem Editor, List<MenuDefinitionEntry> Menus) Editor(params string[] names)
        {
            var menus = names.Select((name, i) => Menu(i + 1, name)).ToList();
            return (Editor(menus, 0), menus);
        }

        private static MenuEditorItem Editor(List<MenuDefinitionEntry> menus, int which)
            => new(menus[which]) { MenusProvider = () => menus };

        private static MenuCellItem Cell(MenuEditorItem editor, int index = 1)
            => editor.Cells.First(c => c.Index == index);

        private static MenuItemDefinition Item(List<MenuDefinitionEntry> menus)
            => menus[0].Items.Find(i => i.Index == 1);

        private static string ByNumber(int id) => string.Format(Strings.Instance.Menu_NewNameFormat, id);

        private static string Gone(int id) => string.Format(Strings.Instance.Menu_OpenMenu_Missing_Format, ByNumber(id));

        // ── The cell's action ────────────────────────────────────

        [Fact]
        public void OpenMenu_IsOffered_WhileTheSlotHasAnotherMenu()
        {
            Assert.DoesNotContain(Cell(Editor("One").Editor).BindingKindOptions, o => o.Value == MenuCellItem.OpenMenuKind);
            Assert.DoesNotContain(Cell(new MenuEditorItem(Menu(1, "One"))).BindingKindOptions,
                o => o.Value == MenuCellItem.OpenMenuKind);

            var cell = Cell(Editor("One", "Two").Editor);
            Assert.Equal(Strings.Instance.MacroAction_Type_OpenMenu,
                Assert.Single(cell.BindingKindOptions, o => o.Value == MenuCellItem.OpenMenuKind).Label);
        }

        [Fact]
        public void TheMenuBox_ListsTheOtherMenusInTheirOrder_AndANamelessOneByItsNumber()
        {
            var (editor, _) = Editor("One", "Two", " ", "Four");
            Assert.Equal(new[] { (2, "Two"), (3, ByNumber(3)), (4, "Four") },
                Cell(editor).MenuOptions.Select(o => (o.Value, o.Label)));
        }

        [Fact]
        public void PickingOpenMenu_TakesTheFirstOtherMenu_AndEachActionClearsTheOthers()
        {
            var (editor, menus) = Editor("One", "Two", "Three");
            editor.MacroNamesProvider = () => new[] { "Jump" };
            var cell = Cell(editor);
            foreach (int other in new[] { 1, 2, MenuCellItem.MacroKind })
            {
                cell.BindingKind = other;
                cell.BindingKind = MenuCellItem.OpenMenuKind;
                var item = Item(menus);
                Assert.Equal((2, 0, 0, 0, ""),
                    (item.OpenMenuId, item.VirtualKey, item.XboxButtons, item.ExtendedButton, item.MacroName));
                Assert.True(cell.ShowMenuPicker);
                Assert.Equal("Two", cell.RowName);
                Assert.Equal(Strings.Instance.MacroAction_Type_OpenMenu + ", Two", cell.Summary);

                cell.SelectedMenuId = 3;
                Assert.Equal(3, Item(menus).OpenMenuId);
                Assert.Equal("Three", cell.RowName);
                cell.BindingKind = other;
                Assert.Equal(0, Item(menus).OpenMenuId);
                Assert.False(cell.ShowMenuPicker);
            }

            cell.BindingKind = MenuCellItem.OpenMenuKind;
            cell.ResetSettingCommand.Execute(nameof(MenuCellItem.BindingKind));
            Assert.Null(Item(menus));
            Assert.True(cell.IsPlaceName);
        }

        [Fact]
        public void APickInOneBox_ClearsWhatTheOthersHeld()
        {
            var (editor, menus) = Editor("One", "Two");
            editor.MacroNamesProvider = () => new[] { "Jump" };
            var cell = Cell(editor);
            (int, int, int, string) Held()
                => (Item(menus).OpenMenuId, Item(menus).VirtualKey, Item(menus).XboxButtons, Item(menus).MacroName);

            cell.SelectedMenuId = 2;
            Assert.Equal((2, 0, 0, ""), Held());
            cell.SelectedMacroName = "Jump";
            Assert.Equal((0, 0, 0, "Jump"), Held());
            cell.SelectedMenuId = 2;
            Assert.Equal((2, 0, 0, ""), Held());
            cell.SelectedKeyVk = 0x51;
            Assert.Equal((0, 0x51, 0, ""), Held());
            cell.SelectedMenuId = 2;
            cell.SelectedButtonFlag = Gamepad.B;
            Assert.Equal((0, 0, (int)Gamepad.B, ""), Held());
            cell.SelectedMenuId = 2;
            Assert.Equal((2, 0, 0, ""), Held());
        }

        /// <summary>A box whose list was replaced writes back a number below 1,
        /// which is no pick.</summary>
        [Fact]
        public void ANumberBelowOne_OrTheSameOne_ChangesNothing()
        {
            var (editor, _) = Editor("One", "Two");
            var cell = Cell(editor);
            cell.SelectedMenuId = 2;
            int edits = 0;
            editor.Changed += () => edits++;
            cell.SelectedMenuId = 0;
            cell.SelectedMenuId = 2;
            Assert.Equal((2, 0), (cell.SelectedMenuId, edits));
        }

        [Fact]
        public void AMenuThatIsGone_StaysPicked_AndMarked()
        {
            var menus = new List<MenuDefinitionEntry> { Menu(1, "One") };
            menus[0].Items.Add(new MenuItemDefinition { Index = 1, OpenMenuId = 9 });
            var cell = Cell(Editor(menus, 0));
            Assert.Equal(MenuCellItem.OpenMenuKind, cell.BindingKind);
            Assert.Contains(cell.BindingKindOptions, o => o.Value == MenuCellItem.OpenMenuKind);
            var gone = Assert.Single(cell.MenuOptions);
            Assert.Equal((9, Gone(9)), (gone.Value, gone.Label));
            Assert.Equal(Gone(9), cell.RowName);
        }

        [Fact]
        public void OpenMenu_WithNoOtherMenu_AuthorsNothing()
        {
            var (editor, menus) = Editor("One");
            Cell(editor).BindingKind = MenuCellItem.OpenMenuKind;
            Assert.Equal(0, Cell(editor).BindingKind);
            Assert.Empty(menus[0].Items);
        }

        /// <summary>The twin of MenuMacroCellTests' round trip: a cell past a
        /// smaller shape keeps what it does.</summary>
        [Fact]
        public void ACellPastASmallerShape_KeepsItsMenu()
        {
            var entry = new MenuDefinitionEntry { MenuId = 1, Kind = MenuKind.Radial, CellCount = 8 };
            entry.Items.Add(new MenuItemDefinition { Index = 5, OpenMenuId = 2 });
            var editor = new MenuEditorItem(entry);
            editor.KindIndex = 1;      // Grid
            editor.CellCount = 4;      // index 5 is now out of reach
            editor.KindIndex = 0;      // Radial
            editor.CellCount = 8;
            Assert.Equal((5, 2), (Assert.Single(entry.Items).Index, entry.Items[0].OpenMenuId));
        }

        // ── The slot's menus, and who names them ─────────────────

        /// <summary>A pad whose first slot has these menus, and a macro with
        /// one Open Menu step.</summary>
        private static (PadViewModel Pad, MacroAction Step) Pad(int stepOpens, params MenuDefinitionEntry[] menus)
        {
            var set = new MappingSet();
            set.Menus.AddRange(menus);
            SettingsManager.SlotMappingSets[0] = set;
            var pad = new PadViewModel(0);
            pad.ReloadMenus();
            var step = new MacroAction { Type = MacroActionType.OpenMenu, OpenMenuId = stepOpens };
            var macro = new MacroItem { Name = "Open" };
            macro.Actions.Add(step);
            pad.Macros.Add(macro);
            return (pad, step);
        }

        private static void Remove(PadViewModel pad, int menuId)
        {
            pad.SelectedMenu = pad.Menus.Single(m => m.Entry.MenuId == menuId);
            pad.RemoveMenuCommand.Execute(null);
        }

        /// <summary>A number a removed menu had stays free while a cell or a
        /// step still names it, or the next menu made would open in its
        /// place.</summary>
        [Fact]
        public void ANewMenu_TakesNoNumberThatACellOrAStepStillNames()
        {
            var one = Menu(1, "One");
            one.Items.Add(new MenuItemDefinition { Index = 1, OpenMenuId = 2 });
            var (pad, step) = Pad(0, one, Menu(2, "Two"));
            Remove(pad, 2);
            pad.AddMenuCommand.Execute(null);
            Assert.Equal(3, pad.SelectedMenu.Entry.MenuId);

            step.OpenMenuId = 7;
            pad.SelectedMenu = pad.Menus[0];
            pad.DuplicateMenuCommand.Execute(null);
            Assert.Equal(8, pad.SelectedMenu.Entry.MenuId);
            Assert.Equal(2, Assert.Single(pad.SelectedMenu.Entry.Items).OpenMenuId);
        }

        [Fact]
        public void AMenusNewName_AndItsRemoval_ShowInEveryCellAndStepThatOpensIt()
        {
            var one = Menu(1, "One");
            one.Items.Add(new MenuItemDefinition { Index = 1, OpenMenuId = 2 });
            var (pad, step) = Pad(2, one, Menu(2, "Two"));
            var cell = Cell(pad.Menus[0]);
            string Reads(string menu) => string.Format(Strings.Instance.MacroAction_OpenMenu_Format, menu);
            Assert.Equal(("Two", Reads("Two")), (cell.RowName, step.DisplayText));

            var raised = new List<string>();
            cell.PropertyChanged += (_, e) => raised.Add("cell " + e.PropertyName);
            step.PropertyChanged += (_, e) => raised.Add("step " + e.PropertyName);
            pad.Menus[1].Name = "Spells";
            Assert.Equal(("Spells", Reads("Spells")), (cell.RowName, step.DisplayText));
            Assert.Contains("cell " + nameof(MenuCellItem.RowName), raised);
            Assert.Contains("cell " + nameof(MenuCellItem.MenuOptions), raised);
            Assert.Contains("step " + nameof(MacroAction.DisplayText), raised);
            Assert.Contains("step " + nameof(MacroAction.OpenMenuChoices), raised);

            // A raise on a step counts as an edit of its macro, so another
            // change to a menu raises none.
            raised.Clear();
            pad.Menus[1].CellCount = 6;
            Assert.DoesNotContain(raised, name => name.StartsWith("step ", StringComparison.Ordinal));

            Remove(pad, 2);
            Assert.Equal((Gone(2), Reads(Gone(2))), (cell.RowName, step.DisplayText));
            Assert.Equal((2, 2), (cell.SelectedMenuId, step.OpenMenuId));
        }

        /// <summary>The cell's Menu box and the step's, bound as PadPage.xaml
        /// binds them. A new list of names clears a box, and the number raised
        /// after it picks the menu again, with no red outline left.</summary>
        [Fact]
        public void TheMenuBoxes_KeepTheirMenu_ThroughANewNameAndARemoval() => RunSta(() =>
        {
            var one = Menu(1, "One");
            one.Items.Add(new MenuItemDefinition { Index = 1, OpenMenuId = 2 });
            var (pad, step) = Pad(2, one, Menu(2, "Two"), Menu(3, "Three"));
            var cell = Cell(pad.Menus[0]);
            var boxes = new[]
            {
                Box(cell, nameof(MenuCellItem.MenuOptions), nameof(MenuCellItem.SelectedMenuId)),
                Box(step, nameof(MacroAction.OpenMenuChoices), nameof(MacroAction.OpenMenuId)),
            };
            var panel = new StackPanel();
            foreach (var box in boxes) panel.Children.Add(box);
            var window = new Window
            {
                Content = panel, Width = 300, Height = 160, ShowActivated = false, ShowInTaskbar = false,
                Left = -10000, Top = -10000, WindowStyle = WindowStyle.None,
            };
            void Shows(string label)
            {
                window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
                foreach (var box in boxes)
                {
                    Assert.Equal(2, box.SelectedValue);
                    Assert.Equal(label, Assert.IsType<MenuIntOption>(box.SelectedItem).Label);
                    Assert.False(Validation.GetHasError(box));
                }
                Assert.Equal((2, 2), (cell.SelectedMenuId, step.OpenMenuId));
            }

            window.Show();
            try
            {
                Shows("Two");
                pad.Menus[1].Name = "Spells";
                Shows("Spells");
                Remove(pad, 2);
                Shows(Gone(2));
                boxes[0].SelectedValue = 3;
                boxes[1].SelectedValue = 3;
                Assert.Equal((3, 3), (cell.SelectedMenuId, step.OpenMenuId));
            }
            finally { window.Close(); }
        });

        private static ComboBox Box(object source, string list, string value)
        {
            var box = new ComboBox { DataContext = source, DisplayMemberPath = "Label", SelectedValuePath = "Value" };
            box.SetBinding(ItemsControl.ItemsSourceProperty, new Binding(list));
            box.SetBinding(Selector.SelectedValueProperty, new Binding(value) { Mode = BindingMode.TwoWay });
            return box;
        }

        private static void RunSta(Action body)
        {
            Exception failure = null;
            var t = new Thread(() =>
            {
                try { body(); }
                catch (Exception ex) { failure = ex; }
                finally { Dispatcher.CurrentDispatcher.InvokeShutdown(); }
            });
            t.SetApartmentState(ApartmentState.STA);
            t.IsBackground = true;
            t.Start();
            Assert.True(t.Join(20000), "STA test body timed out");
            if (failure != null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
        }

        // ── The line under an empty Opens With ───────────────────

        /// <summary>A menu on the same stick as the menu that opens it does not
        /// open by a push, and a keyboard opens by none, so the line names the
        /// menu whose cell opens them. Everywhere else it says what the stick
        /// does, as before.</summary>
        [Fact]
        public void AnEmptyOpensWith_NamesTheMenuWhoseCellOpensThisOne()
        {
            var s = Strings.Instance;
            var menus = new List<MenuDefinitionEntry> { Menu(1, "Wheel"), Menu(2, "Spells") };
            menus[0].Items.Add(new MenuItemDefinition { Index = 2, OpenMenuId = 2 });
            string Line(int which) => Editor(menus, which).OpenRow.Subtitle;
            string byCell = string.Format(s.Menu_OpensWith_Empty_Cell_Format, "Wheel");
            string byPush = string.Format(s.Menu_OpensWith_Empty_Push_Format, Editor(menus, 1).SelectedHost.Label);

            Assert.Equal(byCell, Line(1));
            Assert.Equal(byPush, Line(0));
            menus[1].HostDescriptor = LeftStick;
            Assert.Equal(string.Format(s.Menu_OpensWith_Empty_Push_Format, Editor(menus, 1).SelectedHost.Label), Line(1));

            // The first menu counts where it runs whenever this one does.
            menus[1].HostDescriptor = RightStick;
            menus[0].LayerMask = "L1";
            Assert.Equal(byPush, Line(1));
            menus[1].LayerMask = "L1";
            Assert.Equal(byCell, Line(1));
            menus[0].LayerMask = "Base";
            Assert.Equal(byCell, Line(1));
            menus[1].LayerMask = "";

            // A menu that is off opens nothing.
            menus[0].Enabled = false;
            Assert.Equal(byPush, Line(1));
            menus[1].Kind = MenuKind.Keyboard;
            Assert.Equal(s.Menu_NotRecorded, Line(1));
            menus[0].Enabled = true;
            Assert.Equal(byCell, Line(1));

            // A hotbar shows by its host's down direction, where it has one.
            menus[1].Kind = MenuKind.Hotbar;
            menus[1].HostDescriptor = "Gamepad DPad";
            Assert.Equal(s.Menu_ClickDefault, Line(1));
            menus[1].HostDescriptor = "Custom";
            Assert.Equal(byCell, Line(1));

            // With no cell that opens it, the line is as it was.
            menus[0].Items.Clear();
            menus[1] = Menu(2, "Spells");
            Assert.Equal(byPush, Line(1));
        }

        /// <summary>A menu on another named layer can never open this one, so
        /// the line goes on to one that can, and says what it said before
        /// where none can. Of two that can, the one that runs wherever this
        /// menu does is named.</summary>
        [Fact]
        public void TheLineNames_AMenuThatCanOpenThisOne()
        {
            var menus = new List<MenuDefinitionEntry> { Menu(1, "Wheel"), Menu(2, "Main"), Menu(3, "Keys") };
            menus[2].Kind = MenuKind.Keyboard;
            foreach (var from in menus.Take(2)) from.Items.Add(new MenuItemDefinition { Index = 2, OpenMenuId = 3 });
            void Says(string line) => Assert.Equal(line, Editor(menus, 2).OpenRow.Subtitle);
            string By(string name) => string.Format(Strings.Instance.Menu_OpensWith_Empty_Cell_Format, name);

            Says(By("Wheel"));
            menus[0].LayerMask = "L1";
            Says(By("Main"));
            menus[2].LayerMask = "L2";
            Says(By("Main"));
            menus[2].LayerMask = "L1";
            Says(By("Wheel"));
            menus[1].LayerMask = "L1";
            menus[2].LayerMask = "L2";
            Says(Strings.Instance.Menu_NotRecorded);

            // A menu on any layer opens from both, while their layer runs.
            menus[2].LayerMask = "";
            Says(By("Wheel"));
        }

        /// <summary>The last of a chain waits for its cell only where the menu
        /// between runs too.</summary>
        [Fact]
        public void TheLineFollowsAChain_ThroughMenusThatRunThere()
        {
            var menus = new List<MenuDefinitionEntry> { Menu(1, "Wheel"), Menu(2, "Between"), Menu(3, "Spells") };
            menus[0].Items.Add(new MenuItemDefinition { Index = 2, OpenMenuId = 2 });
            menus[1].Items.Add(new MenuItemDefinition { Index = 2, OpenMenuId = 3 });
            menus[1].HostDescriptor = LeftStick;
            string Line() => Editor(menus, 2).OpenRow.Subtitle;
            string byCell = string.Format(Strings.Instance.Menu_OpensWith_Empty_Cell_Format, "Between");

            Assert.Equal(byCell, Line());
            menus[1].LayerMask = "L1";
            Assert.Equal(string.Format(Strings.Instance.Menu_OpensWith_Empty_Push_Format, Editor(menus, 2).SelectedHost.Label),
                Line());
            menus[2].LayerMask = "L1";
            Assert.Equal(byCell, Line());
        }

        /// <summary>A layer that holds the menu open is what opens it, whatever
        /// cell names it. A hotbar has no such state, and its flag changes
        /// nothing.</summary>
        [Fact]
        public void TheLineSaysThatTheLayerHoldsTheMenuOpen()
        {
            var s = Strings.Instance;
            var menus = new List<MenuDefinitionEntry> { Menu(1, "Wheel"), Menu(2, "Spells") };
            menus[0].Items.Add(new MenuItemDefinition { Index = 2, OpenMenuId = 2 });
            var editor = Editor(menus, 1);
            var row = editor.OpenRow;
            string seen = row.Subtitle;
            row.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(KeyboardInputRow.Subtitle)) seen = row.Subtitle;
            };
            string byCell = string.Format(s.Menu_OpensWith_Empty_Cell_Format, "Wheel");

            Assert.Equal(byCell, seen);
            editor.LayerMask = "L1";
            Assert.Equal(byCell, seen);
            editor.LayerHoldsOpen = true;
            Assert.Equal(s.Menu_LayerHoldsOpen, seen);
            foreach (var kind in new[] { MenuKind.Grid, MenuKind.Keyboard })
            {
                menus[1].Kind = kind;
                Assert.Equal(s.Menu_LayerHoldsOpen, Editor(menus, 1).OpenRow.Subtitle);
            }
            menus[1].Kind = MenuKind.Hotbar;
            Assert.NotEqual(s.Menu_LayerHoldsOpen, Editor(menus, 1).OpenRow.Subtitle);

            menus[1].Kind = MenuKind.Radial;
            editor.ResetLayerCommand.Execute(null);
            Assert.Equal(byCell, seen);
        }

        [Fact]
        public void TheLineUnderAnEmptyOpensWith_FollowsTheOtherMenus()
        {
            var (pad, _) = Pad(0, Menu(1, "Wheel"), Menu(2, "Spells"));
            var row = pad.Menus[1].OpenRow;
            string seen = null;
            row.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(KeyboardInputRow.Subtitle)) seen = row.Subtitle;
            };
            Cell(pad.Menus[0]).SelectedMenuId = 2;
            Assert.Equal(string.Format(Strings.Instance.Menu_OpensWith_Empty_Cell_Format, "Wheel"), seen);
            pad.Menus[0].Name = "Main";
            Assert.Equal(string.Format(Strings.Instance.Menu_OpensWith_Empty_Cell_Format, "Main"), seen);
        }
    }
}
