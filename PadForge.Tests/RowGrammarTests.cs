using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Xml.Linq;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>
    /// How the controller page draws one setting's row, held across the whole
    /// page: where a row's label stands and where its control starts. Each
    /// rule here was broken somewhere on the page in the 6.0.0 screenshots.
    /// </summary>
    public class RowGrammarTests
    {
        private static readonly XNamespace X = "http://schemas.microsoft.com/winfx/2006/xaml";

        private static XDocument Page()
            => XDocument.Parse(ExtrasPageTests.RepoText("PadForge.App", "Views", "PadPage.xaml"));

        private static bool IsCard(XElement e)
            => e.Name.LocalName == "FoldCard" || (string)e.Attribute("Style") == "{StaticResource CardBorder}";

        /// <summary>A card's own rows in the order the page draws them, and
        /// none of a card inside it.</summary>
        private static IEnumerable<XElement> RowsOf(XElement card)
            => card.Descendants().Where(e => e.Name.LocalName == "SettingRow" && e.Ancestors().First(IsCard) == card);

        private static string LabelOf(XElement row)
            => (string)row.Elements().FirstOrDefault(e => e.Name.LocalName == "TextBlock")?.Attribute("Text") ?? "(no label)";

        private static bool IsIndented(XElement row)
            => row.Elements().Any(e => e.Name.LocalName == "TextBlock" && (string)e.Attribute("Style") == "{StaticResource DzSubLabel}");

        /// <summary>An indented row is a setting that obeys a row above it:
        /// Radial Zone Count under Radial Zones, D-Pad Activation under D-Pad
        /// Mode. A card's own switch stands in its head, so a row that obeys
        /// only that switch stands at the card's label column, as Audio
        /// Rumble's rows do. Six rows kept the indent of a switch row the
        /// sections pass moved into their card's head, and stood indented
        /// under nothing (seen in the 6.0.0 screenshots: Max Radius and Inner
        /// Deadzone in from D-Pad Mode, and the EQ's Preamp in from its band
        /// table).</summary>
        [Fact]
        public void AnIndentedRowHasARowOfItsCardAboveIt()
        {
            var page = Page();
            var cards = page.Descendants().Where(IsCard).ToList();
            Assert.True(cards.Count > 40, cards.Count + " cards");
            var alone = new List<string>();
            foreach (var card in cards)
            {
                bool rowAbove = false;
                foreach (var row in RowsOf(card))
                {
                    if (!IsIndented(row)) rowAbove = true;
                    else if (!rowAbove) alone.Add(LabelOf(row));
                }
            }
            Assert.Empty(alone);
        }

        private static bool IsEndsRow(XElement row)
            => row.AncestorsAndSelf().Any(a => a.Attributes().Any(t => t.Name.LocalName == "SettingRow.Ends" && t.Value == "True"));

        /// <summary>An on/off setting's row ends with its switch beside its
        /// reset, and its name takes the room before them, as the boards draw
        /// every switch row. Re-Center When Gyro Turns On had its switch in the
        /// pickers' column, so its name had the label column alone and "On"
        /// stood on a line of its own (seen in the 6.0.0 screenshots). The
        /// Extended card keeps its label column beside its number boxes, as it
        /// was built: it is on no board.</summary>
        [Fact]
        public void ASwitchRowEndsWithItsSwitch()
        {
            var page = Page();
            var extended = page.Descendants().Single(e => (string)e.Attribute(X + "Name") == "ExtendedConfigBar");
            var rows = page.Descendants().Where(e => e.Name.LocalName == "SettingRow"
                && e.Elements().Any(c => c.Name.LocalName == "CheckBox" && (string)c.Attribute("Style") == "{StaticResource SwitchCheckBox}")).ToList();
            Assert.True(rows.Count > 30, rows.Count + " switch rows");
            Assert.Empty(rows.Where(r => !IsEndsRow(r) && !r.Ancestors().Contains(extended)).Select(LabelOf));

            var recenter = rows.Single(r => LabelOf(r).StartsWith("{Binding Pad_GyroRecenterOnEngage,", System.StringComparison.Ordinal));
            Assert.Equal("{StaticResource EndsLabel}", (string)recenter.Elements().First().Attribute("Style"));
        }

        /// <summary>Where a row's control starts in the section that holds
        /// <paramref name="at"/>: its label column and the room after it.</summary>
        private static double ControlColumn(XElement at)
        {
            var label = at.Ancestors()
                .SelectMany(a => a.Elements().Where(r => r.Name.LocalName.EndsWith(".Resources", System.StringComparison.Ordinal)))
                .SelectMany(r => r.Elements())
                .First(s => s.Name.LocalName == "Style" && (string)s.Attribute(X + "Key") == "DzLabel");
            string Setter(string property) => (string)label.Elements().Single(s => (string)s.Attribute("Property") == property).Attribute("Value");
            return double.Parse(Setter("Width"), CultureInfo.InvariantCulture)
                + double.Parse(Setter("Margin").Split(',')[2], CultureInfo.InvariantCulture);
        }

        /// <summary>A picker of one input is a row like the page's other
        /// pickers: its label at the row's middle in the label column, its box
        /// where the row's control starts, and its record and reset buttons
        /// beside the box. The line that names a picked input's device stands
        /// under the row from where the control starts, as the gyro's
        /// calibration line does. The labels stood 4 from the row's top, above
        /// the box's middle, and the trigger Activators' own margin dropped the
        /// 12 after the label column, so their boxes started 12 left of the
        /// pickers over and under them (seen in the 6.0.0 screenshots).</summary>
        [Fact]
        public void AnInputPickerRowIsARowLikeItsNeighbors()
        {
            var page = Page();
            var pickers = page.Descendants().Where(e => e.Name.LocalName == "ComboBox"
                && (string)e.Attribute("ItemsSource") == "{Binding SlotAvailableInputsView}").ToList();
            Assert.Equal(5, pickers.Count);
            foreach (var picker in pickers)
            {
                string input = ((string)picker.Attribute("SelectedItem")).Split(' ', ',')[1];
                var row = picker.Ancestors().First(a => a.Name.LocalName == "SettingRow");
                var parts = row.Elements().Where(e => !e.Name.LocalName.Contains('.')).ToList();
                Assert.Equal("TextBlock", parts[0].Name.LocalName);
                Assert.Null(parts[0].Attribute("VerticalAlignment"));
                Assert.Null(parts[0].Attribute("Margin"));
                // The box and the words in it are the row's control, at its middle.
                Assert.Same(picker.Parent, parts[1]);
                Assert.Equal("Center", (string)parts[1].Attribute("VerticalAlignment"));
                Assert.All(parts.Skip(2), p => Assert.Null(p.Attribute("VerticalAlignment")));
                // The picked input's device, under the row.
                var line = page.Descendants().Single(e => (string)e.Attribute("Text") == "{Binding " + input + ".DeviceLabel}");
                Assert.Same(row, line.ElementsBeforeSelf().Last());
                Assert.Equal(ControlColumn(row), double.Parse(((string)line.Attribute("Margin")).Split(',')[0], CultureInfo.InvariantCulture));
            }
        }

        /// <summary>A number box that is a row's first control starts where
        /// the row's control does, as a picker or a slider there does, and as
        /// Wheel Torque's always has. The value style sets the box 10 after a
        /// slider, and a box with no slider before it kept that 10, so Mouse
        /// Gestures' Flick Distance and Cooldown stood 10 right of the Custom
        /// Activation Input picker between them (seen in the 6.0.0
        /// screenshots). The Extras page's crosshair Picture Size kept its
        /// style's 8 the same way, and a trigger's raw Anti-Deadzone its
        /// style's 6 under the trigger's Range. The Touch Controller's Fade
        /// When Idle (#599) opens its row with a box as well.</summary>
        [Theory]
        [InlineData("PadPage.xaml", 19)]
        [InlineData("ExtrasPage.xaml", 2)]
        public void ANumberBoxThatOpensARowStartsAtItsColumn(string file, int boxes)
        {
            var page = XDocument.Parse(ExtrasPageTests.RepoText("PadForge.App", "Views", file));
            var first = page.Descendants().Where(e => e.Name.LocalName == "SettingRow" && !IsEndsRow(e))
                .Select(r => r.Elements().Where(e => !e.Name.LocalName.Contains('.')).ToList())
                .Where(parts => parts.Count > 1 && parts[0].Name.LocalName == "TextBlock" && parts[1].Name.LocalName == "TextBox"
                    && (string)parts[1].Attribute("Style") is "{StaticResource DzValueEdit}" or "{StaticResource FieldValueEdit}" or "{StaticResource DzDigitEdit}")
                .Select(parts => (Label: (string)parts[0].Attribute("Text"), Margin: (string)parts[1].Attribute("Margin")))
                .ToList();
            Assert.Equal(boxes, first.Count);
            Assert.Empty(first.Where(b => b.Margin == null || double.Parse(b.Margin.Split(',')[0], CultureInfo.InvariantCulture) != 0)
                .Select(b => b.Label));
        }

        /// <summary>Check boxes that are a row's control start their boxes
        /// where the row's control does. The library's check box sets its box
        /// 11 in from its edge, so the Gesture Buttons' first box stood 11
        /// right of the Custom Activation Input picker under it (seen in the
        /// 6.0.0 screenshots). The Gyro On Buttons list's check boxes start
        /// at the column too, held by GyroOnButtonsListTests.</summary>
        [Fact]
        public void CheckBoxesThatAreARowsControlStartAtItsColumn()
        {
            var page = Page();
            var panels = page.Descendants().Where(e => e.Name.LocalName == "SettingRow" && !IsEndsRow(e))
                .Select(r => r.Elements().Where(e => !e.Name.LocalName.Contains('.')).ToList())
                .Where(parts => parts.Count > 1 && parts[0].Name.LocalName == "TextBlock"
                    && parts[1].Name.LocalName is "WrapPanel" or "StackPanel"
                    && parts[1].Elements().Any(c => c.Name.LocalName == "CheckBox" && c.Attribute("Style") == null))
                .Select(parts => parts[1]).ToList();
            var panel = Assert.Single(panels);
            Assert.Contains("Pad_MouseGestures", (string)panel.Parent!.Elements().First().Attribute("Text"));
            var style = Assert.Single(panel.Elements().Single(e => e.Name.LocalName == "WrapPanel.Resources").Elements());
            Assert.Equal("CheckBox", (string)style.Attribute("TargetType"));
            Assert.Equal("{StaticResource {x:Type CheckBox}}", (string)style.Attribute("BasedOn"));
            string padding = (string)style.Elements().Single(s => (string)s.Attribute("Property") == "Padding").Attribute("Value");
            Assert.Equal("0", padding.Split(',')[0]);
            Assert.All(panel.Elements().Where(c => c.Name.LocalName == "CheckBox"), c => Assert.Null(c.Attribute("Padding")));
        }

        /// <summary>A switch row's switch and reset take no margin of their
        /// own: the row stands them at its end, the reset its gap after the
        /// switch, so the switches of a card stand in one column. Stack
        /// Flings' switch kept a margin of 4 and stood 6 pixels left of the
        /// Touchpad card's others, and RPM Shift LEDs' reset one of 8, its
        /// switch 12 pixels left of Set Rotation Range's (seen in the 6.1.0
        /// screenshots).</summary>
        [Fact]
        public void ASwitchRowsSwitchAndResetTakeNoMarginOfTheirOwn()
        {
            var rows = Page().Descendants().Where(e => e.Name.LocalName == "SettingRow" && IsEndsRow(e)).ToList();
            Assert.True(rows.Count > 30, rows.Count + " switch rows");
            var offenders = rows.SelectMany(r => r.Elements()
                    .Where(e => e.Name.LocalName is "CheckBox" or "Button" or "SettingResetButton" && e.Attribute("Margin") != null)
                    .Select(e => LabelOf(r) + " " + e.Name.LocalName))
                .ToList();
            Assert.Empty(offenders);
        }

        /// <summary>A level meter in a card of slider rows is a row like them:
        /// it stands where their sliders stand and is as long, giving way as
        /// they do. The Audio Rumble meters were 320 wide in a panel of their
        /// own and ended between the sliders' end and the value boxes' (seen
        /// in the 6.1.0 screenshots).</summary>
        [Fact]
        public void ALevelMeterEndsWithTheSlidersOverIt()
        {
            var page = Page();
            string sliderMost = (string)page.Root!.Elements().Single(e => e.Name.LocalName.EndsWith(".Resources", System.StringComparison.Ordinal))
                .Elements().Single(e => (string)e.Attribute(X + "Key") == "DzSlider")
                .Elements().Single(s => (string)s.Attribute("Property") == "MaxWidth").Attribute("Value");
            var meters = page.Descendants().Where(e => e.Name.LocalName == "ProgressBar"
                && ((string)e.Attribute("Value") ?? "").Contains("LevelMeter", System.StringComparison.Ordinal)).ToList();
            Assert.Equal(2, meters.Count);
            Assert.All(meters, m =>
            {
                Assert.Equal("SettingRow", m.Parent!.Name.LocalName);
                Assert.Null(m.Attribute("Width"));
                Assert.Equal(sliderMost, (string)m.Attribute("MaxWidth"));
                Assert.Equal("True", m.Attributes().Single(a => a.Name.LocalName == "SettingRow.Fills").Value);
            });
        }

        /// <summary>The value boxes of the in-box gestures' rows take one
        /// width, so their right edges and units stand in one column. Each
        /// was as wide as its number, and Two-Finger Angle's 25.00 stood 5
        /// pixels past the boxes above it (seen in the 6.1.0 screenshots).</summary>
        [Fact]
        public void TheGestureValueBoxesTakeOneWidth()
        {
            var page = Page();
            var boxes = Named(page, "InBoxGesturesFoldCard").Descendants()
                .Where(e => e.Name.LocalName == "TextBox" && (string)e.Attribute("Style") == "{StaticResource DzValueEdit}").ToList();
            Assert.True(boxes.Count >= 10, boxes.Count + " boxes");
            Assert.All(boxes, b => Assert.Equal("{StaticResource GestureValueWidth}", (string)b.Attribute("MinWidth")));
            var width = page.Descendants().Single(e => (string)e.Attribute(X + "Key") == "GestureValueWidth");
            Assert.Equal("56", width.Value);
        }

        /// <summary>A slider row ends in a value box, its unit set apart, as
        /// every slider row of the page does, never in a bare readout. The
        /// IR Pointer card's FPS Speed, Vertical Offset and Smoothing ended in
        /// text such as "0%" (seen in the 6.1.0 screenshots), though each sets
        /// a number a person can type.</summary>
        [Fact]
        public void ASliderRowEndsInAValueBox()
        {
            var readouts = Page().Descendants().Where(e => e.Name.LocalName == "SettingRow" && HoldsSlider(e))
                .Where(r => r.Elements().Any(c => c.Name.LocalName == "TextBlock" && (string)c.Attribute("Style") == "{StaticResource DzValueText}"))
                .Select(LabelOf).ToList();
            Assert.Empty(readouts);
            foreach (string value in new[] { "PointerFpsSpeed", "IrSensorBarCompPercent", "IrSmoothingPercent" })
                Assert.Single(Page().Descendants(), e => e.Name.LocalName == "TextBox"
                    && (string)e.Attribute("Text") == "{Binding " + value + ", Mode=TwoWay, UpdateSourceTrigger=LostFocus}"
                    && (string)e.Attribute("Style") == "{StaticResource DzValueEdit}");
        }

        private static XElement Named(XDocument page, string name)
            => page.Descendants().Single(e => (string)e.Attribute(X + "Name") == name);

        /// <summary>A band's Frequency, Gain and Q boxes stand at the middle
        /// of its row, as its Type picker does, with their numbers at the
        /// boxes' middle. They took the row's 44 and wrote their numbers at
        /// its top, 5 pixels over the picker's words (seen in the 6.1.0
        /// screenshots).</summary>
        [Fact]
        public void TheEqBandsNumberBoxesStandAtTheirRowsMiddle()
        {
            var bands = Page().Descendants().Single(e => e.Name.LocalName == "ItemsControl" && (string)e.Attribute("ItemsSource") == "{Binding EqBands}");
            var boxes = bands.Descendants().Where(e => e.Name.LocalName == "TextBox").ToList();
            Assert.Equal(3, boxes.Count);
            Assert.All(boxes, b => Assert.Equal(("Center", "Center"), ((string)b.Attribute("VerticalAlignment"), (string)b.Attribute("VerticalContentAlignment"))));
        }

        /// <summary>The SOCD card's pickers are the page's pickers: their
        /// words in the picker's face and size and at its inset, and Key
        /// Pairs at the middle of its first pair. The Mode picker's value was
        /// a semibold 12, its words and the pairs' sat 4 from the box's edge,
        /// and Key Pairs stood 4 above its pickers' middle (seen in the 6.1.0
        /// screenshots). A Keyboard + Mouse slot has a twin of the card, whose
        /// frame showed the old look after the gamepad card was fixed.</summary>
        [Theory]
        [InlineData("SocdFoldCard", "Pad_Socd_Pairs_Label")]
        [InlineData("KbmSocdFoldCard", "Pad_Kbm_Socd_Pairs_Label")]
        public void TheSocdCardsPickersAreThePagesPickers(string cardName, string pairsLabel)
        {
            var card = Named(Page(), cardName);
            var pickers = card.Descendants().Where(e => e.Name.LocalName == "ComboBox").ToList();
            Assert.Equal(3, pickers.Count);
            Assert.All(pickers, p => Assert.Null(p.Attribute("Padding")));
            var name = pickers[0].Descendants().First(e => e.Name.LocalName == "TextBlock");
            Assert.Equal("{Binding Name}", (string)name.Attribute("Text"));
            Assert.Null(name.Attribute("FontSize"));
            Assert.Null(name.Attribute("FontWeight"));

            var label = card.Descendants().Single(e => (string)e.Attribute("Text") == "{Binding " + pairsLabel + ", Source={x:Static strings:Strings.Instance}}");
            Assert.Equal("Center", (string)label.Attribute("VerticalAlignment"));
            Assert.Null(label.Attribute("Margin"));
            var band = label.Parent!;
            Assert.Equal(("Grid", "Top"), (band.Name.LocalName, (string)band.Attribute("VerticalAlignment")));
            // At least as tall as a picker, which the app's picker style makes
            // 34, and taller where a language's name takes a second line.
            var app = XDocument.Parse(ExtrasPageTests.RepoText("PadForge.App", "App.xaml"));
            var style = app.Descendants().Single(e => e.Name.LocalName == "Style" && (string)e.Attribute("TargetType") == "ComboBox"
                && (string)e.Attribute("BasedOn") == "{StaticResource DefaultComboBoxStyle}");
            string least = (string)style.Elements().Single(s => (string)s.Attribute("Property") == "MinHeight").Attribute("Value");
            Assert.Equal(least, (string)band.Attribute("MinHeight"));
            Assert.Null(band.Attribute("Height"));
            Assert.Equal("Wrap", (string)label.Attribute("TextWrapping"));
        }

        /// <summary>A menu's setting pickers are as wide as its input
        /// pickers at the least, so every picker of the Opens block ends at
        /// one line and every Record button starts at one. A hotbar's Opens
        /// With picker was 200 where Show or Hide's was 260, and its Record
        /// button stood 60 left of the ones under it (seen in the 6.1.0
        /// screenshots).</summary>
        [Fact]
        public void AMenusPickersStartTheirRecordButtonsAtOneLine()
        {
            var combos = Page().Descendants().Where(e => e.Name.LocalName == "ComboBox").ToList();
            var settings = combos.Where(c => c.Attributes().Any(a => a.Name.LocalName == "ComboBoxWidthBehavior.WidthGroup" && a.Value == "MenuSettingCombos")).ToList();
            var inputs = combos.Where(c => ((string)c.Attribute("ItemsSource") ?? "").EndsWith("ChoicesView}", System.StringComparison.Ordinal)).ToList();
            Assert.Equal(7, settings.Count);
            Assert.True(inputs.Count >= 6, inputs.Count + " input pickers");
            Assert.All(inputs, c => Assert.Equal("260", (string)c.Attribute("MinWidth")));
            Assert.All(settings, c => Assert.Equal("260", (string)c.Attribute("MinWidth")));
        }

        /// <summary>The Trigger Routing pickers of a trigger are one width:
        /// the choices are as wide as the widest of them and the Activator as
        /// wide as they are in English. Each was as wide as its pick, so Mode
        /// on Duplicate (Keep Main Motor) ended 6 right of the pickers over
        /// and under it (seen in the 6.1.0 screenshots).</summary>
        [Fact]
        public void TheTriggerRoutingPickersAreOneWidth()
        {
            var page = Page();
            foreach (string side in new[] { "Left", "Right" })
            {
                var choices = new[] { "TriggerRouteSource", "TriggerRouteMode", "TriggerRouteActivatorMode" }
                    .Select(p => page.Descendants().Single(e => e.Name.LocalName == "ComboBox"
                        && (string)e.Attribute("SelectedValue") == "{Binding " + side + p + ", Mode=TwoWay}")).ToList();
                var activator = page.Descendants().Single(e => e.Name.LocalName == "ComboBox"
                    && (string)e.Attribute("SelectedItem") == "{Binding " + side + "TriggerRouteActivatorSelectedInput, Mode=TwoWay}");
                Assert.All(choices, c =>
                {
                    Assert.Equal("True", c.Attributes().Single(a => a.Name.LocalName == "ComboBoxWidthBehavior.SizeToItems").Value);
                    Assert.Equal("TriggerRoutingCombos", c.Attributes().Single(a => a.Name.LocalName == "ComboBoxWidthBehavior.WidthGroup").Value);
                });
                Assert.All(choices.Append(activator), c => Assert.Equal("260", (string)c.Attribute("MinWidth")));
            }
        }

        /// <summary>A trigger's Activator Mode offers a button that is not
        /// held in general words, While Not Held. It read Release to Aim,
        /// which is the gyro card's word for its own.</summary>
        [Fact]
        public void TheTriggerRoutingActivatorMode_SaysNothingOfAiming()
        {
            var page = Page();
            string TextOf(string mode) => (string)page.Descendants()
                .Single(e => e.Name.LocalName == "ComboBox" && (string)e.Attribute("SelectedValue") == "{Binding " + mode + ", Mode=TwoWay}")
                .Elements().Single(e => (string)e.Attribute("Tag") == "ReleaseToEngage").Attribute("Content");
            foreach (string side in new[] { "Left", "Right" })
                Assert.StartsWith("{Binding Pad_GyroActivation_Release,", TextOf(side + "TriggerRouteActivatorMode"));
        }

        private static bool HoldsSlider(XElement row) => row.Elements().Any(e => e.Name.LocalName == "Slider");

        /// <summary>The Flick Stick card's sliders end at one line: its rows
        /// share a value column that holds Flick Time's number and seconds.
        /// With none, each slider gave way to its own value, and they ended
        /// at seven places (seen in the 6.1.0 screenshots).</summary>
        [Fact]
        public void TheFlickStickSlidersEndAtOneLine()
        {
            var rows = Named(Page(), "FlickStickCard").Descendants().Where(e => e.Name.LocalName == "SettingRow" && HoldsSlider(e)).ToList();
            Assert.Equal(7, rows.Count);
            Assert.Single(rows.Select(r => (string)r.Attribute("ValueWidth")).Distinct());
            Assert.Equal("110", (string)rows[0].Attribute("ValueWidth"));
        }

        /// <summary>A stick's row with no raw value keeps the raw value's
        /// room, so its box stands in the column of the percent boxes over and
        /// under it. Linear's box stood 96 pixels right of them, and Momentum
        /// Glide's, which has no unit either, 122 (seen in the 6.1.0
        /// screenshots).</summary>
        [Fact]
        public void AStickRowWithNoRawValueKeepsItsRoom()
        {
            var page = Page();
            var room = page.Descendants().Single(e => (string)e.Attribute(X + "Key") == "DzDigitRoom");
            var digit = room.Parent!.Elements().Single(e => (string)e.Attribute(X + "Key") == "DzDigitEdit");
            string Setter(XElement style, string property) => (string)style.Elements().Single(s => (string)s.Attribute("Property") == property).Attribute("Value");
            Assert.Equal((Setter(digit, "Width"), Setter(digit, "Margin")), (Setter(room, "Width"), Setter(room, "Margin")));

            XElement RowOf(string binding) => page.Descendants().Single(e => e.Name.LocalName == "SettingRow"
                && e.Elements().Any(c => c.Name.LocalName == "Slider" && ((string)c.Attribute("Value") ?? "").StartsWith(binding, System.StringComparison.Ordinal)));
            string[] Parts(XElement row) => row.Elements().Where(e => !e.Name.LocalName.Contains('.'))
                .Select(e => e.Name.LocalName + "|" + ((string)e.Attribute("Style") ?? "")).ToArray();
            var full = Parts(RowOf("{Binding DeadZoneX,"));
            Assert.Equal(Parts(RowOf("{Binding Linear,")).Select(p => p.Replace("Border|{StaticResource DzDigitRoom}", "TextBox|{StaticResource DzDigitEdit}")), full);
            var glide = RowOf("{Binding MomentumGlide,");
            Assert.Equal(Parts(glide).Select(p => p.Replace("Border|{StaticResource DzDigitRoom}", "TextBox|{StaticResource DzDigitEdit}")), full);
            Assert.Equal("Hidden", (string)glide.Elements().Single(e => (string)e.Attribute("Style") == "{StaticResource DzPercent}").Attribute("Visibility"));
        }

        /// <summary>Beside its live view a part card's settings take a row's
        /// reach, so the resets of its first rows stand in the column of its
        /// More rows' resets. They took 560, and the Gyro card's first
        /// resets stood 100 left of its More rows' (seen in the 6.1.0
        /// screenshots). The live view keeps the 318 it had at the least.</summary>
        [Fact]
        public void APartCardsSettingsTakeARowsReach()
        {
            double Default(System.Windows.DependencyProperty p) => p.GetMetadata(typeof(PadForge.Controls.PartBodyPanel)).DefaultValue is double d ? d : double.NaN;
            Assert.Equal(PadForge.Controls.SettingRow.DefaultReach, Default(PadForge.Controls.PartBodyPanel.SettingsWidthProperty));
            Assert.Equal(318, Default(PadForge.Controls.PartBodyPanel.LiveLeastWidthProperty));
            var (side, settings, live) = PadForge.Controls.PartBodyPanel.Widths(1000, Default(PadForge.Controls.PartBodyPanel.SideBySideWidthProperty),
                PadForge.Controls.SettingRow.DefaultReach, 22, 318);
            Assert.True(side);
            Assert.Equal((660.0, 318.0), (settings, live));
            Assert.False(PadForge.Controls.PartBodyPanel.Widths(999, 900, PadForge.Controls.SettingRow.DefaultReach, 22, 318).SideBySide);
        }

        /// <summary>A source's device name shows on two lines before it is
        /// trimmed, as its 34 allows. Its lines took the face's own spacing,
        /// over 17 at 13, so the second did not fit and a name beside the Trim
        /// Stick mark read "DualSense Wirele…" on one line (seen in the 6.1.0
        /// screenshots). The name is drawn as the page writes it, in the body
        /// face, at the width that mark left it.</summary>
        [Fact]
        public void ASourcesDeviceNameShowsOnTwoLines()
        {
            var name = Named(Page(), "DeviceName");
            string family = (string)XDocument.Parse(ExtrasPageTests.RepoText("PadForge.App", "App.xaml")).Descendants()
                .Single(e => e.Name.LocalName == "FontFamily" && e.Attributes().Any(a => a.Name.LocalName == "Key" && a.Value == "BodyFontFamily"));
            double Number(string attribute) => double.Parse((string)name.Attribute(attribute), CultureInfo.InvariantCulture);
            double height = 0;
            var thread = new System.Threading.Thread(() =>
            {
                var text = new System.Windows.Controls.TextBlock
                {
                    Text = "DualSense Wireless Controller",
                    FontFamily = new System.Windows.Media.FontFamily(family),
                    FontSize = Number("FontSize"),
                    LineHeight = Number("LineHeight"),
                    MaxHeight = Number("MaxHeight"),
                    TextWrapping = System.Windows.TextWrapping.Wrap,
                    TextTrimming = System.Windows.TextTrimming.CharacterEllipsis,
                };
                if (name.Attribute("LineStackingStrategy") is { } strategy)
                    text.LineStackingStrategy = System.Enum.Parse<System.Windows.LineStackingStrategy>(strategy.Value);
                text.Measure(new System.Windows.Size(108, double.PositiveInfinity));
                height = text.DesiredSize.Height;
            });
            thread.SetApartmentState(System.Threading.ApartmentState.STA);
            thread.Start();
            Assert.True(thread.Join(30000));
            Assert.True(height >= 2 * Number("LineHeight") - 0.5, "the name takes " + height + ", one line");
        }

        /// <summary>The Lighting Hold picker is capped at its widest option
        /// in the language, so in English its reset stands in the column of
        /// the card's resets. A row asks for its picker's cap, and the 534
        /// that holds the Spanish last option put the reset about 90 right of
        /// the others (seen in the 6.1.0 screenshots).</summary>
        [Fact]
        public void TheLightingHoldPickerIsCappedAtItsOptions()
        {
            Assert.Equal(412, PadForge.Views.PadPage.LightingHoldCap(new[] { 120.0, 351.8, 162.4 }));
            string code = ExtrasPageTests.RepoText("PadForge.App", "Views", "PadPage.xaml.cs");
            Assert.Contains("SizeLightingHold();", code);
            Assert.Contains("picker.MaxWidth = LightingHoldCap(widths);", code);

            // English's widest option, in the body face at a picker's 14,
            // leaves the reset its room inside the reach after the label
            // column of 170 and 12.
            string family = (string)XDocument.Parse(ExtrasPageTests.RepoText("PadForge.App", "App.xaml")).Descendants()
                .Single(e => e.Name.LocalName == "FontFamily" && e.Attributes().Any(a => a.Name.LocalName == "Key" && a.Value == "BodyFontFamily"));
            var face = new System.Windows.Media.Typeface(new System.Windows.Media.FontFamily(family), System.Windows.FontStyles.Normal,
                System.Windows.FontWeights.Normal, System.Windows.FontStretches.Normal);
            var s = PadForge.Resources.Strings.Strings.Instance;
            var widths = new[] { s.Pad_Lighting_ClaimLevel_Colors, s.Pad_Lighting_ClaimLevel_Power, s.Pad_Lighting_ClaimLevel_HostMode }
                .Select(t => new System.Windows.Media.FormattedText(t, CultureInfo.InvariantCulture, System.Windows.FlowDirection.LeftToRight, face, 14,
                    System.Windows.Media.Brushes.Black, 1.0).WidthIncludingTrailingWhitespace);
            double cap = PadForge.Views.PadPage.LightingHoldCap(widths);
            Assert.True(cap < 534, "English's cap is " + cap);
            Assert.True(PadForge.Controls.SettingRow.DefaultReach - 182 - cap >= 40, "English's cap of " + cap + " leaves the reset no room");
        }
    }
}
