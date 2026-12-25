using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Threading;
using System.Xml.Linq;
using PadForge.Common.Input;
using PadForge.Engine;
using PadForge.Engine.Data;
using PadForge.Engine.Menus;
using PadForge.Resources.Strings;
using PadForge.Services;
using PadForge.ViewModels;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>
    /// Open Menu in the menu editor (#630): the cell's action with its Menu
    /// box, the numbers a new menu may take, a menu's new name and its removal
    /// wherever another place names it, a macro that goes to another
    /// controller, and the line under an empty Opens With. A cell and a macro
    /// step hold the menu's number, so a rename changes nothing they save, and
    /// a menu that is gone stays picked and marked.
    /// </summary>
    [Collection("SettingsManagerStatics")]
    public class OpenMenuEditorTests : IDisposable
    {
        private const string RightStick = "Gamepad RightStick", LeftStick = "Gamepad LeftStick";

        private readonly MappingSet[] _sets = SettingsManager.SlotMappingSets;
        private readonly SettingsCollection _devices = SettingsManager.UserSettings;

        public OpenMenuEditorTests()
        {
            SettingsManager.SlotMappingSets = new MappingSet[InputManager.MaxPads];
            SettingsManager.UserSettings = new SettingsCollection();
        }

        public void Dispose()
        {
            SettingsManager.SlotMappingSets = _sets;
            SettingsManager.UserSettings = _devices;
        }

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

        /// <summary>How a step reads that opens this menu.</summary>
        private static string Reads(string menu) => string.Format(Strings.Instance.MacroAction_OpenMenu_Format, menu);

        /// <summary>A new list clears a box's pick, so the number has to be
        /// raised after it.</summary>
        private static void ListBeforeNumber(List<string> raised, string list, string number)
        {
            Assert.Contains(list, raised);
            Assert.True(raised.IndexOf(number) > raised.IndexOf(list), string.Join(", ", raised));
        }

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
            cell.SelectedMacroName = "Jump";
            cell.SelectedKeyVk = 0x51;
            Assert.Equal((0, 0x51, 0, ""), Held());
            cell.SelectedMacroName = "Jump";
            cell.SelectedButtonFlag = Gamepad.B;
            Assert.Equal((0, 0, (int)Gamepad.B, ""), Held());
        }

        /// <summary>The page shows a Menu box once it hears that it may.</summary>
        [Fact]
        public void PickingOpenMenu_TellsThePageToShowTheMenuBox()
        {
            var raised = new List<string>();
            var cell = Cell(Editor("One", "Two").Editor);
            cell.PropertyChanged += (_, e) => raised.Add(e.PropertyName);
            cell.BindingKind = MenuCellItem.OpenMenuKind;
            Assert.Contains(nameof(MenuCellItem.ShowMenuPicker), raised);
            ListBeforeNumber(raised, nameof(MenuCellItem.MenuOptions), nameof(MenuCellItem.SelectedMenuId));

            raised.Clear();
            var step = new MacroAction();
            step.PropertyChanged += (_, e) => raised.Add(e.PropertyName);
            step.Type = MacroActionType.OpenMenu;
            Assert.Contains(nameof(MacroAction.IsOpenMenuType), raised);
            ListBeforeNumber(raised, nameof(MacroAction.OpenMenuChoices), nameof(MacroAction.OpenMenuId));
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

        private static void SetMenus(int slot, params MenuDefinitionEntry[] menus)
        {
            var set = new MappingSet();
            set.Menus.AddRange(menus);
            SettingsManager.SlotMappingSets[slot] = set;
        }

        /// <summary>A slot with these menus.</summary>
        private static PadViewModel Slot(int slot, params MenuDefinitionEntry[] menus)
        {
            SetMenus(slot, menus);
            var pad = new PadViewModel(slot);
            pad.ReloadMenus();
            return pad;
        }

        /// <summary>A macro on a slot, with one Open Menu step for each
        /// number.</summary>
        private static MacroItem Opens(PadViewModel pad, params int[] menus)
        {
            var macro = new MacroItem { Name = "Open" };
            foreach (int menu in menus)
                macro.Actions.Add(new MacroAction { Type = MacroActionType.OpenMenu, OpenMenuId = menu });
            pad.Macros.Add(macro);
            return macro;
        }

        /// <summary>A pad whose first slot has these menus, and a macro with
        /// one Open Menu step.</summary>
        private static (PadViewModel Pad, MacroAction Step) Pad(int stepOpens, params MenuDefinitionEntry[] menus)
        {
            var pad = Slot(0, menus);
            return (pad, Opens(pad, stepOpens).Actions[0]);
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

        /// <summary>An input reads a cell as "Menu 2 Item 1", and keeps that
        /// text when menu 2 is removed. A new menu under that number would press
        /// what the removed one pressed. A device counts on its own slot
        /// alone.</summary>
        [Theory]
        [InlineData("nothing", 2)]
        [InlineData("a mapping", 3)]
        [InlineData("a key of a mapping", 3)]
        [InlineData("a layer", 3)]
        [InlineData("another menu's Opens With", 3)]
        [InlineData("a macro's trigger", 3)]
        [InlineData("the gyro of a device", 3)]
        [InlineData("the gyro of a device on another slot", 2)]
        [InlineData("the haptic mirror of a device", 3)]
        public void ANewMenu_TakesNoNumberThatAnInputStillReads(string reader, int number)
        {
            const string Input = "Menu 2 Item 1";
            var (pad, _) = Pad(0, Menu(1, "One"), Menu(2, "Two"));
            var set = SettingsManager.SlotMappingSets[0];
            switch (reader)
            {
                case "a mapping":
                    set.Rows.Add(new MappingRow { Target = "ButtonA", Sources = { new MappingSource { Descriptor = Input } } });
                    break;
                case "a key of a mapping":
                    set.Rows.Add(new MappingRow
                    {
                        Target = "LeftThumbAxisX",
                        Sources = { new MappingSource { Kind = "Ramped", ParamUp = "Button 5", ParamDown = Input } },
                    });
                    break;
                case "a layer":
                    set.ShiftActivators.Add(new ShiftActivator { LayerMask = "Aim", LayerName = "Aim", Descriptor = Input });
                    break;
                case "another menu's Opens With":
                    KeyboardMenuDefaults.SetOpenInput(set.Menus[0], new KeyboardInput(Input));
                    break;
                case "a macro's trigger":
                    pad.Macros[0].TriggerInputs = $"in:{Guid.Empty}:sd:{Input}";
                    break;
                case "the gyro of a device":
                case "the gyro of a device on another slot":
                    var device = new UserSetting { InstanceGuid = Guid.NewGuid(), MapTo = reader.EndsWith("slot") ? 1 : 0 };
                    device.SetPadSetting(new PadSetting { GyroActivation = "Aim=Hold,Any,Button 4|" + Input });
                    SettingsManager.UserSettings.Items.Add(device);
                    break;
                case "the haptic mirror of a device":
                    pad.GetOrCreateDeviceConfig(Guid.NewGuid()).AudioMirrorEngageButton = Input;
                    break;
            }
            Remove(pad, 2);
            pad.AddMenuCommand.Execute(null);
            Assert.Equal(number, pad.SelectedMenu.Entry.MenuId);
        }

        [Fact]
        public void AMenusNewName_AndItsRemoval_ShowInEveryCellAndStepThatOpensIt()
        {
            var one = Menu(1, "One");
            one.Items.Add(new MenuItemDefinition { Index = 1, OpenMenuId = 2 });
            var (pad, step) = Pad(2, one, Menu(2, "Two"));
            var cell = Cell(pad.Menus[0]);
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

        /// <summary>The slot's menus are loaded again after a paste of a
        /// controller, a Copy From and a profile, where macros may
        /// stay.</summary>
        [Fact]
        public void MenusLoadedAgain_ShowInAStepThatStayed()
        {
            var (pad, step) = Pad(2, Menu(1, "One"), Menu(2, "Two"));
            var raised = new List<string>();
            step.PropertyChanged += (_, e) => raised.Add(e.PropertyName);
            SetMenus(0, Menu(1, "One"), Menu(2, "Spells"));
            pad.ReloadMenus();
            Assert.Equal(Reads("Spells"), step.DisplayText);
            Assert.Contains(nameof(MacroAction.DisplayText), raised);
            ListBeforeNumber(raised, nameof(MacroAction.OpenMenuChoices), nameof(MacroAction.OpenMenuId));
        }

        [Fact]
        public void AStepAddedToAMacroOfTheSlot_OffersTheSlotsMenus()
        {
            var (pad, _) = Pad(0, Menu(1, "One"), Menu(2, "Two"));
            pad.Macros[0].AddActionCommand.Execute(null);
            var step = pad.Macros[0].Actions[1];
            step.Type = MacroActionType.OpenMenu;
            Assert.Equal(new[] { Strings.Instance.Common_None, "One", "Two" }, step.OpenMenuChoices.Select(o => o.Label));
        }

        /// <summary>None, "Menu 3" and the mark of a menu that is gone are
        /// words of the program's language.</summary>
        [Fact]
        public void ANewLanguage_ShowsInAStep()
        {
            var (_, step) = Pad(9, Menu(1, "One"));
            var raised = new List<string>();
            step.PropertyChanged += (_, e) => raised.Add(e.PropertyName);
            typeof(MacroAction).GetMethod("OnCultureChanged", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(step, null);
            Assert.Contains(nameof(MacroAction.DisplayText), raised);
            ListBeforeNumber(raised, nameof(MacroAction.OpenMenuChoices), nameof(MacroAction.OpenMenuId));
        }

        /// <summary>The cell's Menu box and the step's, as PadPage.xaml binds
        /// them. A new list of names clears a box, and the number raised after
        /// it picks the menu again, with no red outline left.</summary>
        [Fact]
        public void TheMenuBoxes_KeepTheirMenu_ThroughANewNameAndARemoval() => RunSta(() =>
        {
            var one = Menu(1, "One");
            one.Items.Add(new MenuItemDefinition { Index = 1, OpenMenuId = 2 });
            var (pad, step) = Pad(2, one, Menu(2, "Two"), Menu(3, "Three"));
            var cell = Cell(pad.Menus[0]);
            var boxes = new[] { CellBox(cell), StepBox(step) };
            OnScreen(boxes, show =>
            {
                void Shows(string label)
                {
                    show(2, label);
                    Assert.Equal((2, 2), (cell.SelectedMenuId, step.OpenMenuId));
                }
                Shows("Two");
                pad.Menus[1].Name = "Spells";
                Shows("Spells");
                Remove(pad, 2);
                Shows(Gone(2));
                boxes[0].SelectedValue = 3;
                boxes[1].SelectedValue = 3;
                Assert.Equal((3, 3), (cell.SelectedMenuId, step.OpenMenuId));
            });
        });

        /// <summary>Shows boxes in a window off the screen. The body gets the
        /// check that every box shows a number under a name.</summary>
        private static void OnScreen(ComboBox[] boxes, Action<Action<int, string>> body)
        {
            var panel = new StackPanel();
            foreach (var box in boxes) panel.Children.Add(box);
            var window = new Window
            {
                Content = panel, Width = 300, Height = 160, ShowActivated = false, ShowInTaskbar = false,
                Left = -10000, Top = -10000, WindowStyle = WindowStyle.None,
            };
            window.Show();
            try
            {
                body((number, label) =>
                {
                    window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
                    foreach (var box in boxes)
                    {
                        Assert.Equal(number, box.SelectedValue);
                        Assert.Equal(label, Assert.IsType<MenuIntOption>(box.SelectedItem).Label);
                        Assert.False(Validation.GetHasError(box));
                    }
                });
            }
            finally { window.Close(); }
        }

        private static readonly Lazy<XDocument> s_page = new(() => XDocument.Load(
            AuditDelta20260823Tests.FindRepoFile(Path.Combine("PadForge.App", "Views", "PadPage.xaml"))));

        private static ComboBox CellBox(MenuCellItem cell) => PageBox(cell,
            box => ((string)box.Attribute("Visibility"))?.Contains("{Binding ShowMenuPicker,", StringComparison.Ordinal) == true);

        private static ComboBox StepBox(MacroAction step) => PageBox(step, box => box.Ancestors().Any(
            a => (string)a.Attribute(XName.Get("Key", "http://schemas.microsoft.com/winfx/2006/xaml")) == "StepFieldsOpenMenu"));

        /// <summary>A box over <paramref name="source"/> with the list, the
        /// pick and the two paths that the page's own box has.</summary>
        private static ComboBox PageBox(object source, Func<XElement, bool> which)
        {
            var written = Assert.Single(s_page.Value.Descendants(), e => e.Name.LocalName == "ComboBox" && which(e));
            Binding Bound(string property)
            {
                string text = (string)written.Attribute(property);
                var parts = Regex.Match(text ?? "", @"^\{Binding (\w+)(?:, Mode=(\w+))?\}$");
                Assert.True(parts.Success, property + " reads " + text);
                return new Binding(parts.Groups[1].Value)
                {
                    Mode = parts.Groups[2].Success ? Enum.Parse<BindingMode>(parts.Groups[2].Value) : BindingMode.Default,
                };
            }
            Assert.Equal(nameof(MenuIntOption.Label), (string)written.Attribute("DisplayMemberPath"));
            var box = new ComboBox
            {
                DataContext = source,
                DisplayMemberPath = (string)written.Attribute("DisplayMemberPath"),
                SelectedValuePath = (string)written.Attribute("SelectedValuePath"),
            };
            box.SetBinding(ItemsControl.ItemsSourceProperty, Bound("ItemsSource"));
            box.SetBinding(Selector.SelectedValueProperty, Bound("SelectedValue"));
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

        // ── A macro that goes to another controller ──────────────

        /// <summary>A menu's number counts from 1 on every controller, so a
        /// step that goes to another one finds its menu there by kind and name,
        /// on every way a macro has. Where the controller has none, the step
        /// opens nothing and says so, under a number no menu there has: its own
        /// while it is free, else a new one. "Map" is a grid there, and number 9
        /// named nothing where it came from.</summary>
        [Theory]
        [InlineData("Paste")]
        [InlineData("Paste of a controller")]
        [InlineData("Copy From")]
        public void AStepOnAnotherController_OpensTheMenuOfItsName_OrNone(string way)
        {
            var map = Menu(3, "Map");
            map.Kind = MenuKind.Grid;
            var from = Slot(0, Menu(1, "Weapons"), Menu(2, "Magic"), Menu(3, "Map"), Menu(5, "Radio"), Menu(6, ""));
            var macro = Opens(from, 1, 2, 3, 5, 6, 9, 1);
            var to = Slot(1, Menu(1, "Magic"), Menu(2, "Emotes"), map, Menu(6, " "), Menu(9, "Chat"));

            if (way == "Paste") Assert.True(MainWindow.PasteMacros(to, MainWindow.CopiedMacroText(from, macro)));
            else if (way == "Copy From") MainWindow.CopyMacros(from, to);
            else MainWindow.ApplySlotMacrosFromClipboard(to, SettingsService.SerializeMacrosToClipboard(
                new[] { SettingsService.BuildMacroDataForMacro(macro, 0) }, from.SlotMenus()));

            var steps = Assert.Single(to.Macros).Actions;
            Assert.Equal(new[] { 10, 1, 11, 5, 6, 12, 10 }, steps.Select(s => s.OpenMenuId));
            Assert.Equal(new[] { Gone(10), "Magic", Gone(11), Gone(5), ByNumber(6), Gone(12), Gone(10) }.Select(Reads),
                steps.Select(s => s.DisplayText));
            Assert.Equal(new[] { 1, 2, 3, 5, 6, 9, 1 }, macro.Actions.Select(s => s.OpenMenuId));
        }

        [Fact]
        public void OfTwoMenusOfItsName_AStepTakesTheOneWithItsNumber()
        {
            var from = Slot(0, Menu(2, "Magic"));
            Opens(from, 2);
            var to = Slot(1, Menu(1, "Magic"), Menu(2, "MAGIC"));
            MainWindow.CopyMacros(from, to);
            Assert.Equal(2, Assert.Single(to.Macros).Actions[0].OpenMenuId);
        }

        /// <summary>The macro clipboard names the menus its steps open and no
        /// others. A text without them, as the clipboard of a macro was before
        /// it named any, leaves the numbers.</summary>
        [Fact]
        public void AClipboardThatNamesNoMenus_LeavesTheNumbers()
        {
            var from = Slot(0, Menu(1, "Weapons"), Menu(2, "Magic"));
            var data = new[] { SettingsService.BuildMacroDataForMacro(Opens(from, 2), 0) };
            var named = SettingsService.TryParseMacroClipboard(SettingsService.SerializeMacrosToClipboard(data, from.SlotMenus()));
            Assert.Equal((2, "Magic"), (Assert.Single(named.Menus).MenuId, named.Menus[0].Name));

            string text = SettingsService.SerializeMacrosToClipboard(data);
            Assert.DoesNotContain("\"Menus\"", text);
            var to = Slot(1, Menu(1, "Magic"), Menu(2, "Emotes"));
            Assert.True(MainWindow.PasteMacros(to, text));
            Assert.Equal(2, to.Macros[0].Actions[0].OpenMenuId);

            data = new[] { SettingsService.BuildMacroDataForMacro(new MacroItem { Name = "Jump" }, 0) };
            Assert.DoesNotContain("\"Menus\"", SettingsService.SerializeMacrosToClipboard(data, from.SlotMenus()));
        }

        /// <summary>The clipboard names a menu as it was called at the copy, and
        /// the menu may take another name before the paste.</summary>
        [Fact]
        public void APaste_FindsAMenuThatWasRenamedSinceTheCopy()
        {
            var pad = Slot(0, Menu(1, "One"), Menu(2, "Two"));
            string text = MainWindow.CopiedMacroText(pad, Opens(pad, 2));
            pad.Menus[1].Name = "Spells";
            Assert.True(MainWindow.PasteMacros(pad, text));
            Assert.Equal((2, Reads("Spells")), (pad.Macros[1].Actions[0].OpenMenuId, pad.Macros[1].Actions[0].DisplayText));

            Remove(pad, 2);
            Assert.True(MainWindow.PasteMacros(pad, text));
            Assert.Equal((2, Reads(Gone(2))), (pad.Macros[2].Actions[0].OpenMenuId, pad.Macros[2].Actions[0].DisplayText));
        }

        /// <summary>A slot that gets other menus settles its own steps the same
        /// way, and the box of a step on the page follows, also where the new
        /// menus have the old numbers and names.</summary>
        [Fact]
        public void TheStepsBox_FollowsItsMenu_WhenTheSlotGetsOtherMenus() => RunSta(() =>
        {
            var (pad, step) = Pad(2, Menu(1, "One"), Menu(2, "Two"));
            void Get(params MenuDefinitionEntry[] menus)
            {
                var before = pad.SlotMenus();
                SetMenus(0, menus);
                pad.SettleOpenMenus(pad.Macros, before);
                pad.ReloadMenus();
            }
            OnScreen(new[] { StepBox(step) }, show =>
            {
                show(2, "Two");
                Get(Menu(1, "Two"), Menu(2, "One"));
                show(1, "Two");
                var grid = Menu(1, "Two");
                grid.Kind = MenuKind.Grid;
                Get(grid, Menu(2, "One"));
                show(3, Gone(3));
                Assert.Equal(3, step.OpenMenuId);
            });
        });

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

        /// <summary>Of two linked menus that one layer holds open, the layer
        /// opens the one whose cell leads to the other, whichever sticks steer
        /// them. The other one's line names the menu whose cell opens it, and
        /// the tooltip of its Steer With does not say that the layer does. A
        /// keyboard opens with the layer all the same.</summary>
        [Fact]
        public void OfTwoLinkedMenusOneLayerHoldsOpen_TheSecondNamesTheMenuWhoseCellOpensIt()
        {
            var s = Strings.Instance;
            var menus = new List<MenuDefinitionEntry> { Menu(1, "Wheel"), Menu(2, "Spells", LeftStick) };
            menus[0].Items.Add(new MenuItemDefinition { Index = 2, OpenMenuId = 2 });
            foreach (var menu in menus) (menu.LayerMask, menu.LayerHoldsOpen) = ("L1", true);
            string byCell = string.Format(s.Menu_OpensWith_Empty_Cell_Format, "Wheel");
            void Says(int which, string line)
            {
                var editor = Editor(menus, which);
                Assert.Equal(line, editor.OpenRow.Subtitle);
                Assert.Equal(line == s.Menu_LayerHoldsOpen ? s.Menu_Host_SteerWith_Caption : s.Menu_HostInput_Caption,
                    editor.HostInputCaption);
            }

            Says(0, s.Menu_LayerHoldsOpen);
            Says(1, byCell);
            menus[1].Kind = MenuKind.Grid;
            Says(1, byCell);

            // In a circle the layer opens the one that stands first.
            menus[1].Items.Add(new MenuItemDefinition { Index = 2, OpenMenuId = 1 });
            Says(0, s.Menu_LayerHoldsOpen);
            Says(1, byCell);

            // Only a menu that the same layer holds open too stands before it.
            menus[0].LayerHoldsOpen = false;
            Says(1, s.Menu_LayerHoldsOpen);
            (menus[0].LayerHoldsOpen, menus[0].LayerMask) = (true, "L2");
            Says(1, s.Menu_LayerHoldsOpen);
            (menus[0].LayerMask, menus[0].Enabled) = ("L1", false);
            Says(1, s.Menu_LayerHoldsOpen);
            menus[0].Enabled = true;
            Says(1, byCell);
            menus[1].Kind = MenuKind.Keyboard;
            Says(1, s.Menu_LayerHoldsOpen);
        }

        /// <summary>A layer that holds the menu open is what opens it, also when
        /// a cell of a menu that opens by a push names it. A hotbar has no such
        /// state, and its flag changes nothing.</summary>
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

        /// <summary>Open for Text Boxes says when that switch opens the
        /// keyboard and names no other way. A keyboard with an empty Opens
        /// With and no layer that holds it is opened by another menu's cell
        /// all the same.</summary>
        [Fact]
        public void TheTextBoxSwitch_NamesNoOtherWayToOpenTheKeyboard()
        {
            var menus = new List<MenuDefinitionEntry> { Menu(1, "Wheel"), Menu(2, "Keys") };
            menus[0].Items.Add(new MenuItemDefinition { Index = 2, OpenMenuId = 2 });
            menus[1].Kind = MenuKind.Keyboard;
            var keyboard = Editor(menus, 1);
            Assert.Equal(string.Format(Strings.Instance.Menu_OpensWith_Empty_Cell_Format, "Wheel"), keyboard.OpenRow.Subtitle);
            Assert.False(keyboard.LayerHoldsOpen);

            string caption = LocaleFiles.Read("Strings.resx")["Menu_OpenOnTextFocus_Caption"];
            Assert.DoesNotContain("input above", caption);
            Assert.DoesNotContain("layer", caption, StringComparison.OrdinalIgnoreCase);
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

            // One layer opens the first of two that it holds open, and the
            // second one's line and tooltip follow.
            string caption = null;
            pad.Menus[1].PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(MenuEditorItem.HostInputCaption)) caption = pad.Menus[1].HostInputCaption;
            };
            foreach (int which in new[] { 1, 0 })
            {
                pad.Menus[which].LayerMask = "L1";
                pad.Menus[which].LayerHoldsOpen = true;
                Assert.Equal(which == 1
                    ? (Strings.Instance.Menu_LayerHoldsOpen, Strings.Instance.Menu_Host_SteerWith_Caption)
                    : (string.Format(Strings.Instance.Menu_OpensWith_Empty_Cell_Format, "Main"), Strings.Instance.Menu_HostInput_Caption),
                    (seen, caption));
            }
        }
    }
}
