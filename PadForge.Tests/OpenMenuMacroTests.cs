using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Xml.Serialization;
using PadForge.Engine;
using PadForge.Engine.Menus;
using PadForge.Resources.Strings;
using PadForge.Services;
using PadForge.ViewModels;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>
    /// The Open Menu macro step (#630): its number, what it saves, its place in
    /// the type list, the Menu box and the words the step reads as. What the
    /// step does is OpenMenuRuntimeTests', in both evaluators.
    /// </summary>
    public class OpenMenuMacroTests
    {
        private static Strings S => Strings.Instance;

        private static string ByNumber(int id) => string.Format(S.Menu_NewNameFormat, id);

        [Fact]
        public void OpenMenu_StaysAt76()
            => Assert.Equal(76, (int)MacroActionType.OpenMenu);

        /// <summary>The menu's number is written for an Open Menu step that
        /// names one, and for nothing else, so every other saved macro keeps
        /// its shape.</summary>
        [Fact]
        public void TheStepsMenu_IsSavedByNumber_AndOnlyByAStepThatNamesOne()
        {
            var macro = new MacroItem { Name = "Open" };
            macro.Actions.Add(new MacroAction { Type = MacroActionType.OpenMenu, OpenMenuId = 3 });
            macro.Actions.Add(new MacroAction { Type = MacroActionType.Delay, OpenMenuId = 3 });
            macro.Actions.Add(new MacroAction { Type = MacroActionType.OpenMenu });

            var serializer = new XmlSerializer(typeof(MacroData));
            using var written = new StringWriter();
            serializer.Serialize(written, SettingsService.BuildMacroDataForMacro(macro, 0));
            Assert.Equal("<OpenMenuId>3</OpenMenuId>", Assert.Single(Regex.Matches(written.ToString(), "<OpenMenuId>.*?</OpenMenuId>")).Value);

            using var read = new StringReader(written.ToString());
            var back = SettingsService.LoadMacroFromData((MacroData)serializer.Deserialize(read), VirtualControllerType.Xbox, null);
            Assert.Equal(new[] { (MacroActionType.OpenMenu, 3), (MacroActionType.Delay, 0), (MacroActionType.OpenMenu, 0) },
                back.Actions.Select(a => (a.Type, a.OpenMenuId)));
        }

        [Fact]
        public void TheTypeList_OffersIt_AfterSwitchLayer()
        {
            var choices = MacroTypeCatalog.Choices.ToList();
            int at = choices.FindIndex(c => c.Type == MacroActionType.OpenMenu);
            Assert.Equal(MacroActionType.SwitchLayer, choices[at - 1].Type);
            Assert.Equal((S.MacroAction_Type_OpenMenu, S.Macro_Cat_Layers, S.Macro_OpenMenu_Hint),
                (choices[at].Label, choices[at].Category, choices[at].Tooltip));
        }

        /// <summary>The step's line and the tooltip of a cell's Menu box name
        /// both cases in which nothing opens: the menu's layer is not active,
        /// and no device on the slot can steer it. The second holds for the
        /// three styles they name and not for a Keyboard, which opens without
        /// such a device (OpenMenuRuntimeTests).</summary>
        [Fact]
        public void TheStepsLine_AndTheCellsTooltip_NameTheMenusADeviceMustSteer()
        {
            var english = LocaleFiles.Read("Strings.resx");
            foreach (string key in new[] { "Macro_OpenMenu_Hint", "Menu_OpenMenuPicker_Tip" })
            {
                string text = english[key];
                Assert.Contains("layer is not active", text);
                Assert.Contains($"{english["Menu_Style_Radial"]}, {english["Menu_Style_Grid"]} or {english["Menu_Style_Hotbar"]} opens only when a device on this slot can steer it", text);
                Assert.DoesNotContain(english["Menu_Style_Keyboard"], text);
            }
        }

        [Fact]
        public void TheStepReads_ItsMenuByName_OrThatItIsGone()
        {
            var menus = new List<MenuDefinitionEntry> { new() { MenuId = 2, Name = "Spells" }, new() { MenuId = 3, Name = "" } };
            var step = new MacroAction { Type = MacroActionType.OpenMenu, MenusProvider = () => menus };
            string Reads(string menu) => string.Format(S.MacroAction_OpenMenu_Format, menu);
            string gone = string.Format(S.Menu_OpenMenu_Missing_Format, ByNumber(4));

            Assert.Equal(S.MacroAction_Type_OpenMenu, step.DisplayText);
            Assert.Equal(new[] { (0, S.Common_None), (2, "Spells"), (3, ByNumber(3)) },
                step.OpenMenuChoices.Select(o => (o.Value, o.Label)));
            step.OpenMenuId = 2;
            Assert.Equal(Reads("Spells"), step.DisplayText);
            step.OpenMenuId = 3;
            Assert.Equal(Reads(ByNumber(3)), step.DisplayText);
            step.OpenMenuId = 4;
            Assert.Equal(Reads(gone), step.DisplayText);
            Assert.Equal((4, gone), (step.OpenMenuChoices[^1].Value, step.OpenMenuChoices[^1].Label));

            // A step on no slot knows no names.
            step.MenusProvider = null;
            Assert.Equal(Reads(ByNumber(4)), step.DisplayText);

            step.ResetSettingCommand.Execute(nameof(MacroAction.OpenMenuId));
            Assert.Equal(0, step.OpenMenuId);
            step.OpenMenuId = -5;
            Assert.Equal(0, step.OpenMenuId);
        }
    }
}
