using PadForge.Engine.Data;
using PadForge.Engine.Menus;
using PadForge.Resources.Strings;
using PadForge.Services;
using PadForge.ViewModels;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>
    /// The menu editor's Opens With on a Radial Ring, a Touch Grid and a Hotbar
    /// (#603): which rows each style shows, the Steer With label, the line
    /// under an empty Opens With by host, Opens On once it is set with the
    /// menu's own descriptions, two buttons recorded together, a style change,
    /// a hotbar's Show or Hide saved before Opens With took it, and a freed
    /// button leaving a ring's Opens With.
    /// </summary>
    public class MenuOpenerEditorTests
    {
        private const string Dev = "6f1d2a3b-5c4e-4a70-9b1e-00000000a1b2";

        private static MenuEditorItem Menu(MenuKind kind, string host = "Gamepad RightStick")
            => new(new MenuDefinitionEntry { MenuId = 1, Kind = kind, CellCount = 4, HostDescriptor = host });

        private static RecorderService.RecordedPress Press(string a, string b = "")
            => new(a, Dev, b, b.Length > 0 ? Dev : "");

        [Fact]
        public void ARingAndAGrid_ShowOpensWith_AndSteerWith()
        {
            foreach (var kind in new[] { MenuKind.Radial, MenuKind.Grid })
            {
                var e = Menu(kind);
                Assert.True(e.ShowsOpensWithRow);
                Assert.False(e.ShowsOpensOnRow);
                Assert.Equal(Strings.Instance.Menu_Host_SteerWith, e.HostInputLabel);
                Assert.Equal(Strings.Instance.Menu_Host_SteerWith_OpenerTip, e.HostInputTip);
                Assert.Equal(Strings.Instance.Menu_Reset_SteerWith, e.HostResetTip);
                Assert.Equal(Strings.Instance.Menu_OpensWith_Caption, e.OpensWithTip);
                Assert.Equal(Strings.Instance.Menu_OpensWith_Caption, e.OpenRow.OpenerTip);
                Assert.Equal(Strings.Instance.Menu_OpenPress_Tip, e.OpenPressTip);
            }
        }

        [Fact]
        public void AKeyboard_KeepsItsOwnRows_AndAHotbar_ShowsOpensWithAsShowOrHide()
        {
            var k = Menu(MenuKind.Keyboard);
            Assert.True(k.ShowsOpensWithRow);
            Assert.True(k.ShowsOpensOnRow);
            Assert.Equal(Strings.Instance.Menu_Keyboard_OpensWith_Caption, k.OpensWithTip);
            Assert.Equal(Strings.Instance.Menu_Keyboard_OpenPress_Tip, k.OpenPressTip);
            Assert.Equal(Strings.Instance.Menu_Keyboard_OpenPress_Press_Desc, k.OpenPressOptions[0].Description);
            Assert.Equal(Strings.Instance.Menu_NotRecorded, k.OpenRow.Subtitle);

            var h = Menu(MenuKind.Hotbar, "Gamepad DPad");
            Assert.False(h.ShowsOpensWithRow);
            Assert.False(h.ShowsOpensOnRow);
            Assert.Equal(Strings.Instance.Menu_HostInput, h.HostInputLabel);
            Assert.Equal(Strings.Instance.Menu_Reset_HostInput, h.HostResetTip);
            Assert.Equal(Strings.Instance.Menu_HostInput_Tip, h.HostInputTip);
            Assert.Equal(Strings.Instance.Menu_ClickDefault, h.OpenRow.Subtitle);
        }

        [Theory]
        [InlineData("Gamepad RightStick")]
        [InlineData("Gamepad LeftStick")]
        [InlineData("Custom")]
        public void AnEmptyOpensWith_OnAStick_SaysPushingItOpensTheMenu(string host)
        {
            var e = Menu(MenuKind.Radial, host);
            Assert.Equal(string.Format(Strings.Instance.Menu_OpensWith_Empty_Push_Format, e.SelectedHost.Label),
                e.OpenRow.Subtitle);
        }

        [Fact]
        public void AnEmptyOpensWith_SaysPressingTheButtons_OrTouchingThePad()
        {
            var s = Strings.Instance;
            Assert.Equal(string.Format(s.Menu_OpensWith_Empty_Press_Format, s.Menu_Host_DPad),
                Menu(MenuKind.Radial, "Gamepad DPad").OpenRow.Subtitle);
            Assert.Equal(string.Format(s.Menu_OpensWith_Empty_Press_Format, s.Menu_Host_FaceButtons),
                Menu(MenuKind.Grid, "Gamepad Diamond").OpenRow.Subtitle);
            Assert.Equal(string.Format(s.Menu_OpensWith_Empty_Touch_Format, string.Format(s.Menu_Host_Touchpad_Format, 1)),
                Menu(MenuKind.Grid, "Touchpad 0").OpenRow.Subtitle);
        }

        [Fact]
        public void TheLineUnderAnEmptyOpensWith_FollowsTheHost()
        {
            var e = Menu(MenuKind.Radial);
            string seen = null;
            e.OpenRow.PropertyChanged += (_, a) =>
            {
                if (a.PropertyName == nameof(KeyboardInputRow.Subtitle)) seen = e.OpenRow.Subtitle;
            };
            e.SelectedHost = e.HostOptions[2];
            Assert.Equal(string.Format(Strings.Instance.Menu_OpensWith_Empty_Press_Format, Strings.Instance.Menu_Host_DPad), seen);
        }

        [Fact]
        public void TwoButtonsRecordedOnARing_AreItsOpensWith_AndOpensOnShowsWithTheMenusDescriptions()
        {
            var e = Menu(MenuKind.Radial);
            bool raised = false;
            e.PropertyChanged += (_, a) => raised |= a.PropertyName == nameof(MenuEditorItem.ShowsOpensOnRow);

            Assert.True(e.TryApplyKeyboardPress(e.OpenRow, Press("Button 4", "Button 5")));
            Assert.Equal(new KeyboardInput("Button 4", Dev, "Button 5", Dev), KeyboardMenuDefaults.OpenInput(e.Entry));
            Assert.True(e.ShowsOpensOnRow);
            Assert.True(raised);
            Assert.Equal(Strings.Instance.Menu_OpenPress_Press_Desc, e.OpenPressOptions[0].Description);
            Assert.Equal(Strings.Instance.Menu_OpenPress_WhileHeld_Desc, e.OpenPressOptions[2].Description);
            Assert.Equal(KeyboardOpenPress.Press, e.Entry.OpenPress);
            e.OpenPressIndex = (int)KeyboardOpenPress.WhileHeld;
            Assert.Equal(KeyboardOpenPress.WhileHeld, e.Entry.OpenPress);

            e.OpenRow.ResetInputCommand.Execute(null);
            Assert.True(KeyboardMenuDefaults.OpenInput(e.Entry).IsEmpty);
            Assert.False(e.ShowsOpensOnRow);
        }

        [Fact]
        public void TurningARingIntoAHotbar_MakesItsOpensWithTheShowOrHide_AndBack()
        {
            var e = Menu(MenuKind.Radial);
            Assert.True(e.TryApplyKeyboardPress(e.OpenRow, Press("Button 4")));

            e.KindIndex = 3;
            Assert.False(e.ShowsOpensWithRow);
            Assert.False(e.ShowsOpensOnRow);
            Assert.Equal(new KeyboardInput("Button 4", Dev), e.OpenRow.Input);
            Assert.Equal(Strings.Instance.Menu_HostInput, e.HostInputLabel);

            e.KindIndex = 0;
            Assert.True(e.ShowsOpensWithRow);
            Assert.True(e.ShowsOpensOnRow);
            Assert.Equal(Strings.Instance.Menu_Host_SteerWith, e.HostInputLabel);
        }

        [Fact]
        public void AHotbarsShowOrHide_SavedBeforeOpensWith_ShowsInTheRow_AndTheFirstEditReplacesIt()
        {
            var h = Menu(MenuKind.Hotbar, "Gamepad DPad");
            h.Entry.HotbarShowDescriptor = "Button 9";
            Assert.Equal(new KeyboardInput("Button 9"), h.OpenRow.Input);
            Assert.Equal(new KeyboardInput("Button 9"), MenuHotbar.ShowInput(h.Entry));

            Assert.True(h.TryApplyKeyboardPress(h.OpenRow, Press("Button 4", "Button 5")));
            Assert.Equal("", h.Entry.HotbarShowDescriptor);
            Assert.Equal(new KeyboardInput("Button 4", Dev, "Button 5", Dev), MenuHotbar.ShowInput(h.Entry));
            Assert.False(h.ShowsOpensOnRow);

            h.OpenRow.ResetInputCommand.Execute(null);
            Assert.True(MenuHotbar.ShowInput(h.Entry).IsEmpty);
            Assert.Equal("Gamepad DPadDown", MenuHotbar.ControlDescriptor(h.Entry, HotbarControl.Show));
        }

        [Fact]
        public void TurningAHotbarIntoARing_RereadsTheWholeRow()
        {
            var h = Menu(MenuKind.Hotbar, "Gamepad DPad");
            h.Entry.HotbarShowDescriptor = "Button 9";
            var raised = new System.Collections.Generic.List<string>();
            h.OpenRow.PropertyChanged += (_, a) => raised.Add(a.PropertyName);

            h.KindIndex = 0;
            Assert.True(h.OpenRow.Input.IsEmpty);
            Assert.Contains(nameof(KeyboardInputRow.SelectedKey), raised);
            Assert.Contains(nameof(KeyboardInputRow.ChoicesView), raised);
            Assert.Contains(nameof(KeyboardInputRow.Subtitle), raised);
            Assert.Equal(string.Format(Strings.Instance.Menu_OpensWith_Empty_Press_Format, Strings.Instance.Menu_Host_DPad),
                h.OpenRow.Subtitle);
        }

        [Fact]
        public void ResettingAShowOrHideSavedBeforeOpensWith_ClearsIt()
        {
            var h = Menu(MenuKind.Hotbar, "Gamepad DPad");
            h.Entry.HotbarShowDescriptor = "Button 9";
            h.OpenRow.ResetInputCommand.Execute(null);
            Assert.Equal("", h.Entry.HotbarShowDescriptor);
            Assert.True(MenuHotbar.ShowInput(h.Entry).IsEmpty);
        }

        [Fact]
        public void AFreedButton_LeavesARingsOpensWith_AndKeepsAnotherMenus()
        {
            var ms = new MappingSet();
            var ring = new MenuDefinitionEntry { MenuId = 1, Kind = MenuKind.Radial };
            KeyboardMenuDefaults.SetOpenInput(ring, new KeyboardInput("Button 4", Dev, "Button 5", Dev));
            var grid = new MenuDefinitionEntry { MenuId = 2, Kind = MenuKind.Grid };
            KeyboardMenuDefaults.SetOpenInput(grid, new KeyboardInput("Button 6", Dev));
            ms.Menus.Add(ring);
            ms.Menus.Add(grid);

            Assert.True(FreedButtonCleanup.ClearSet(ms, (d, n) => d == Dev && n == "Button 5"));
            Assert.True(KeyboardMenuDefaults.OpenInput(ring).IsEmpty);
            Assert.Equal(new KeyboardInput("Button 6", Dev), KeyboardMenuDefaults.OpenInput(grid));
        }
    }
}
