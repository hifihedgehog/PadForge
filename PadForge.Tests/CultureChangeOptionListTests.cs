using System.Collections;
using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Reflection;
using System.Text.RegularExpressions;
using PadForge.Common;
using PadForge.Common.Input.Twitch;
using PadForge.Engine;
using PadForge.Engine.Common;
using PadForge.Engine.Data;
using PadForge.Engine.Menus;
using PadForge.Resources.Strings;
using PadForge.Services;
using PadForge.ViewModels;

namespace PadForge.Tests
{
    /// <summary>Flipping CurrentUICulture is process-global state: run in
    /// isolation so parallel tests that read localized strings never observe
    /// the mid-test switch (3 unrelated tests failed exactly that way on
    /// this file's first run).</summary>
    [CollectionDefinition("CultureSwitching", DisableParallelization = true)]
    public class CultureSwitchingCollection { }

    /// <summary>
    /// Live language switching must rebuild every localized picker list.
    /// The failure mode this locks against is silent: a static readonly
    /// backing list (or an x:Static ItemsSource) captures the labels once
    /// at class load, the language change updates every directly-bound
    /// string, and only the dropdowns keep the old language. That exact
    /// bug shipped in the menu editor and the mapping grid's Kind picker
    /// (owner report 2026-07-16).
    /// </summary>
    [Collection("CultureSwitching")]
    public class CultureChangeOptionListTests
    {
        /// <summary>A test class that changes the language runs beside no
        /// other, or a test in another collection reads its words in the middle.
        /// Four classes were in a collection that only keeps its own members
        /// apart, and one gave a test of the recorder Spanish words on
        /// 2026-12-24.</summary>
        [Fact]
        public void EveryTestClassThatChangesTheLanguage_RunsAlone()
        {
            var types = typeof(CultureChangeOptionListTests).Assembly.GetTypes().Where(t => !t.IsNested).ToList();
            var alone = types.Where(t => t.GetCustomAttribute<CollectionDefinitionAttribute>()?.DisableParallelization == true)
                .Select(t => (string)t.GetCustomAttributesData().Single(d => d.AttributeType == typeof(CollectionDefinitionAttribute)).ConstructorArguments[0].Value)
                .ToHashSet();
            // Text in quotes is not a call.
            var quoted = new Regex("\"(?:[^\"\\\\\n]|\\\\.)*\"");
            var changing = PeripheralOutputStaticsMembershipTests.EveryClass()
                .Where(c => quoted.Replace(c.Code, "\"\"").Contains("Strings.ChangeCulture(", StringComparison.Ordinal)).Select(c => c.Name).ToHashSet();
            var found = types.Where(t => changing.Contains(t.Name) && PeripheralOutputStaticsMembershipTests.HasTests(t)).ToList();
            Assert.Contains(typeof(CultureChangeOptionListTests), found);
            Assert.Contains(typeof(RemotePlaySettingsPageTests), found);
            Assert.DoesNotContain(typeof(LanguageCatalogTests), found);
            var beside = found.Where(t => !alone.Contains(PeripheralOutputStaticsMembershipTests.CollectionOf(t) ?? string.Empty)).Select(t => t.Name).ToList();
            Assert.True(beside.Count == 0, "these test classes change the language while other tests run: " + string.Join(", ", beside));
        }

        /// <summary>Flips to German, asserts the menu editor option lists and
        /// the fire-mode description re-resolve, then restores the culture
        /// in a finally so no other test observes the switch.</summary>
        [Fact]
        public void MenuEditorOptionLists_RebuildOnCultureChange()
        {
            var before = CultureInfo.CurrentUICulture;
            try
            {
                Strings.ChangeCulture(CultureInfo.GetCultureInfo("en"));
                var editor = new MenuEditorItem(new MenuDefinitionEntry());
                string fireEn = editor.FireOptions[0].Label;
                string fireDescEn = editor.SelectedFireDescription;
                string kindEn = editor.KindOptions[0].Label;
                string bindEn = editor.Cells[0].BindingKindOptions[0].Label;

                Strings.ChangeCulture(CultureInfo.GetCultureInfo("de"));

                Assert.NotEqual(fireEn, editor.FireOptions[0].Label);
                Assert.NotEqual(fireDescEn, editor.SelectedFireDescription);
                Assert.NotEqual(kindEn, editor.KindOptions[0].Label);
                Assert.NotEqual(bindEn, editor.Cells[0].BindingKindOptions[0].Label);

                // The rebuilt lists must resolve to the ACTIVE culture's
                // resources, not merely differ from English.
                Assert.Equal(Strings.Instance.Menu_Fire_Click, editor.FireOptions[0].Label);
                Assert.Equal(Strings.Instance.Menu_Fire_Click_Desc, editor.SelectedFireDescription);
            }
            finally
            {
                Strings.ChangeCulture(before);
            }
        }

        /// <summary>The row of a Custom Expression's variable reads in the new
        /// language: what it follows, what stands there while it follows
        /// nothing, and the name of its Record button.</summary>
        [Fact]
        public void AVariablesRow_IsNamedAgainOnCultureChange()
        {
            var before = CultureInfo.CurrentUICulture;
            try
            {
                Strings.ChangeCulture(CultureInfo.GetCultureInfo("en"));
                var macro = new MacroItem();
                MacroExpressionVariable[] variables = [new(), new() { RawButton = 4 }, new() { Source = MacroTriggerSource.GameTelemetry }];
                var shown = new (string Text, string Record)[variables.Length];
                for (int i = 0; i < variables.Length; i++)
                {
                    var (row, variable) = (i, variables[i]);
                    macro.TriggerExpressionVariables.Add(variable);
                    shown[row] = (variable.DisplaySummary, variable.RecordTooltip);
                    // A page reads a text again when its row says that it changed.
                    variable.PropertyChanged += (_, e) =>
                    {
                        if (e.PropertyName == nameof(MacroExpressionVariable.DisplaySummary)) shown[row].Text = variable.DisplaySummary;
                        if (e.PropertyName == nameof(MacroExpressionVariable.RecordTooltip)) shown[row].Record = variable.RecordTooltip;
                    };
                }
                var english = shown.ToArray();

                Strings.ChangeCulture(CultureInfo.GetCultureInfo("de"));

                Assert.Equal(variables.Select(v => (v.DisplaySummary, v.RecordTooltip)), shown);
                Assert.All(shown.Zip(english), row =>
                {
                    Assert.NotEqual(row.Second.Text, row.First.Text);
                    Assert.NotEqual(row.Second.Record, row.First.Record);
                });
                // The language holds its listeners weakly.
                GC.KeepAlive(macro);
            }
            finally
            {
                Strings.ChangeCulture(before);
            }
        }

        /// <summary>The live preview on the Devices page names its rows when a
        /// device is picked. After a language change the axes, the media keys,
        /// the tags, the phrases and the named buttons kept the old language
        /// until the device was picked again. A row stays the same row, so one
        /// that is lit stays lit.</summary>
        [Theory]
        [InlineData("joystick")]
        [InlineData("head tracker")]
        [InlineData("falcon")]
        [InlineData("microphone")]
        [InlineData("nfc reader")]
        [InlineData("media keys")]
        [InlineData("twitch chat")]
        [InlineData("analog keyboard")]
        [InlineData("dualshock 2")]
        public void TheRowsOfADevicesPreview_AreNamedAgainOnCultureChange(string device)
        {
            // Every list of the page whose rows have a name.
            static object[] Rows(DevicesViewModel page) => [.. typeof(DevicesViewModel).GetProperties()
                .Where(p => p.PropertyType.IsGenericType && p.PropertyType.GetGenericTypeDefinition() == typeof(ObservableCollection<>)
                    && p.PropertyType.GetGenericArguments()[0] is var row && row.Name.EndsWith("DisplayItem", StringComparison.Ordinal)
                    && row.GetProperty("Name") != null)
                .SelectMany(p => ((IEnumerable)p.GetValue(page)).Cast<object>())];
            static string Name(object row) => (string)row.GetType().GetProperty("Name").GetValue(row);
            var before = CultureInfo.CurrentUICulture;
            try
            {
                Strings.ChangeCulture(CultureInfo.GetCultureInfo("en"));
                var page = Previewing(device);
                var rows = Rows(page);
                Assert.NotEmpty(rows);
                var shown = rows.Select(Name).ToArray();
                var english = shown.ToArray();
                for (int i = 0; i < rows.Length; i++)
                {
                    int at = i;
                    // A page reads a name again when its row says that it changed.
                    ((INotifyPropertyChanged)rows[at]).PropertyChanged += (_, e) =>
                    {
                        if (e.PropertyName == "Name") shown[at] = Name(rows[at]);
                    };
                }

                Strings.ChangeCulture(CultureInfo.GetCultureInfo("de"));

                Assert.Equal(Rows(Previewing(device)).Select(Name), shown);
                Assert.NotEqual(english, shown);
                Assert.Equal(rows, Rows(page));
                // The language holds its listeners weakly.
                GC.KeepAlive(page);
            }
            finally
            {
                Strings.ChangeCulture(before);
            }
        }

        /// <summary>The Devices page with that device picked.</summary>
        private static DevicesViewModel Previewing(string device)
        {
            var page = new DevicesViewModel();
            switch (device)
            {
                case "joystick": page.RebuildRawStateCollections([0, 5, CustomInputState.MaxAxis], [0], 1); break;
                case "head tracker": page.RebuildRawStateCollections([0, 5], [], 0, isHeadTracker: true); break;
                case "falcon": page.RebuildRawStateCollections([0, 2], [], 0, isFalcon: true); break;
                case "microphone": page.RebuildRawStateCollections([], [], 0, voiceButtonBase: 0, isMicrophone: true); break;
                case "nfc reader": page.RebuildRawStateCollections([], [], 0, isNfc: true); break;
                case "media keys": page.RebuildRawStateCollections([], [], 0, consumerButtons: MediaKeyChips()); break;
                case "twitch chat":
                    page.RebuildRawStateCollections([], [], 0, isTwitchChat: true,
                        namedObjects: [new DeviceObjectItem { Name = TwitchChatDevice.AnyCommandName, ObjectTypeGuid = ObjectGuid.Button }]);
                    break;
                case "analog keyboard":
                    var keys = new AnalogKeyInputState();
                    keys.Set(0x2C, 0.5f);
                    page.UpdateAnalogKeys(keys);
                    break;
                case "dualshock 2": page.UpdateBlissBoxPressure(new byte[12]); break;
                default: throw new ArgumentOutOfRangeException(nameof(device));
            }
            return page;
        }

        private static List<ConsumerButtonDisplayItem> MediaKeyChips() => (List<ConsumerButtonDisplayItem>)typeof(InputService)
            .GetMethod("BuildConsumerPreviewItems", BindingFlags.NonPublic | BindingFlags.Static)
            .Invoke(null, [new UserDevice { CapType = InputDeviceType.ConsumerControl }]);

        /// <summary>A media key outside the table has a name made of its
        /// number. The mapping picker translated its word and the Devices page
        /// showed it in English in every language.</summary>
        [Fact]
        public void AnUnusualMediaKeysChip_ReadsAsInTheMappingPicker()
        {
            const ushort usage = 0x0199;
            var slots = (ConcurrentDictionary<ushort, int>)typeof(RawInputListener)
                .GetField("_dynamicUsageSlots", BindingFlags.NonPublic | BindingFlags.Static).GetValue(null);
            var before = CultureInfo.CurrentUICulture;
            bool added = false;
            try
            {
                Strings.ChangeCulture(CultureInfo.GetCultureInfo("de"));
                added = slots.TryAdd(usage, ConsumerUsageTable.Fixed.Length);
                string picker = MappingDisplayResolver.LocalizeObjectName(ConsumerUsageTable.DynamicName(usage));
                Assert.NotEqual(ConsumerUsageTable.DynamicName(usage), picker);
                Assert.Contains(MediaKeyChips(), chip => chip.Name == picker);
            }
            finally
            {
                if (added) slots.TryRemove(usage, out _);
                Strings.ChangeCulture(before);
            }
        }

        /// <summary>Haitian Creole and Chuukese share LCID 4096, the number
        /// .NET gives every language Windows has none for. The option lists
        /// were stamped with the LCID, so a switch from one to the other kept
        /// the first one's text (#505). Each probe reads differently in the
        /// two languages, which the loop checks first, so the test cannot
        /// pass on two equal lists.</summary>
        [Fact]
        public void OptionLists_FollowASwitchBetweenLanguagesThatShareAnLcid()
        {
            var before = CultureInfo.CurrentUICulture;
            var haitian = CultureInfo.GetCultureInfo("ht");
            var chuukese = CultureInfo.GetCultureInfo("chk");
            Assert.Equal(haitian.LCID, chuukese.LCID);
            try
            {
                var mapping = new MappingItem("Gyro", "MotionGyro", MappingCategory.Motion);
                var kbm = new KbmSlotConfig();
                var editor = new MenuEditorItem(new MenuDefinitionEntry());

                Strings.ChangeCulture(haitian);
                string[] first = Probe(mapping, kbm, editor);

                Strings.ChangeCulture(chuukese);
                string[] second = Probe(mapping, kbm, editor);
                var s = Strings.Instance;
                string[] expected =
                {
                    s.Pad_Mapping_Kind_Direct,
                    s.Pad_Combine_MaxAbs_Name,
                    s.Pad_Mapping_MotionSpeed_Name,
                    s.Pad_Kbm_Surfaces_MouseOnly_Name,
                    s.Pad_Kbm_Socd_Mode_Off_Name,
                    s.Key_Up,
                    s.Menu_Fire_Click,
                    s.Curve_Linear,
                    s.Curve_Linear,
                    // The menu cell's key list takes the macro editor's name
                    // for the key, which reads Key_Up.
                    MacroAction.VirtualKeyDisplayName(VirtualKey.Up),
                };
                Assert.Equal(s.Key_Up, expected[^1]);

                for (int i = 0; i < expected.Length; i++)
                {
                    Assert.NotEqual(expected[i], first[i]);
                    Assert.Equal(expected[i], second[i]);
                }
            }
            finally
            {
                Strings.ChangeCulture(before);
            }
        }

        /// <summary>The first option of each cached list, in the order the
        /// test above expects them.</summary>
        private static string[] Probe(MappingItem mapping, KbmSlotConfig kbm, MenuEditorItem editor)
        {
            StickConfigItem.EnsurePresetsCultureCurrent();
            TriggerConfigItem.EnsurePresetsCultureCurrent();
            return new[]
            {
                MappingSourceItem.KindOptions[0].Name,
                mapping.AvailableCombineModes.Single(o => o.Value == "MaxAbs").Name,
                mapping.MotionResponseOptions[0].Name,
                kbm.AvailableKbmSurfaces.Single(o => o.Value == "MouseOnly").Name,
                kbm.AvailableSocdModes.Single(o => o.Value == "Off").Name,
                KbmSlotConfig.GetKeyOptions().Single(o => o.Vk == 0x26).Label,
                editor.FireOptions[0].Label,
                StickConfigItem.CurvePresetNames[0],
                TriggerConfigItem.CurvePresetNames[0],
                editor.Cells[0].KeyOptions.Single(o => o.Vk == 0x26).Label,
            };
        }

        [Fact]
        public void MappingKindOptions_RebuildOnCultureChange()
        {
            var before = CultureInfo.CurrentUICulture;
            try
            {
                Strings.ChangeCulture(CultureInfo.GetCultureInfo("en"));
                string en = MappingSourceItem.KindOptions[0].Name;

                Strings.ChangeCulture(CultureInfo.GetCultureInfo("de"));
                Assert.Equal(Strings.Instance.Pad_Mapping_Kind_Direct,
                    MappingSourceItem.KindOptions[0].Name);
                Assert.NotEqual(en, MappingSourceItem.KindOptions[0].Name);
            }
            finally
            {
                Strings.ChangeCulture(before);
            }
        }
    }
}
