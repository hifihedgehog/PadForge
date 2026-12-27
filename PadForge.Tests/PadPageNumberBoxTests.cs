using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using PadForge.ViewModels;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>
    /// The number boxes beside the sliders of a controller's page show at
    /// most two decimals. A slider that moves in tenths hands over
    /// 2.3000000000000003 for 2.3, and a box whose binding has no format
    /// showed every digit of it.
    /// </summary>
    public class PadPageNumberBoxTests
    {
        /// <summary>The boxes whose number is whole anyway: the slider beside
        /// the box moves in whole steps, or the property rounds.</summary>
        private static readonly string[] WholeNumbers =
        {
            "FrequencyHz", "AxisEntry.DeadZone", "Value",
            "GyroSensitivityH_DegPerTurn", "GyroSensitivityV_DegPerTurn",
        };

        private static string Xaml()
        {
            var d = new DirectoryInfo(AppContext.BaseDirectory);
            while (d != null && !File.Exists(Path.Combine(d.FullName, "PadForge.sln")))
                d = d.Parent;
            Assert.NotNull(d);
            return File.ReadAllText(Path.Combine(d.FullName, "PadForge.App", "Views", "PadPage.xaml"));
        }

        /// <summary>The path of each box's text, with the options of its binding.</summary>
        private static (string Path, string Options)[] Boxes() =>
            Regex.Matches(Xaml(), @"<TextBox\b[^>]*>")
                .Select(box => Regex.Match(box.Value, @"\bText=""\{Binding\s+(?:Path=)?([\w.]+)([^""]*)"""))
                .Where(text => text.Success)
                .Select(text => (text.Groups[1].Value, text.Groups[2].Value))
                .ToArray();

        /// <summary>Whether some view model has a decimal number of this name.</summary>
        private static bool IsDecimal(string path)
        {
            string name = path.Split('.').Last();
            return typeof(StickConfigItem).Assembly.GetTypes()
                .Where(type => type.Namespace == typeof(StickConfigItem).Namespace)
                .Any(type => type.GetProperties().Any(p => p.Name == name
                    && (p.PropertyType == typeof(double) || p.PropertyType == typeof(float))));
        }

        [Fact]
        public void EveryDecimalNumbersBox_HasAFormat()
        {
            var boxes = Boxes();
            Assert.Contains(boxes, box => box.Path == "DeadZoneX");
            var bare = boxes
                .Where(box => !box.Options.Contains("StringFormat") && !box.Options.Contains("Converter"))
                .Select(box => box.Path)
                .Where(path => !WholeNumbers.Contains(path) && IsDecimal(path))
                .ToArray();
            Assert.True(bare.Length == 0, "no format on: " + string.Join(", ", bare));
        }

        [Theory]
        [InlineData(nameof(StickConfigItem.DeadZoneX))]
        [InlineData(nameof(StickConfigItem.AntiDeadZoneY))]
        [InlineData(nameof(StickConfigItem.Linear))]
        [InlineData(nameof(StickConfigItem.CenterOffsetX))]
        public void AStepOfTheSlider_ReadsAsTheNumberItIs(string path) => RunSta(() =>
        {
            double step = 23 * 0.1;
            Assert.NotEqual(2.3, step);
            var property = typeof(StickConfigItem).GetProperty(path);
            var stick = new StickConfigItem(0, "Left Stick");
            property.SetValue(stick, step);

            Match format = Regex.Match(Boxes().First(box => box.Path == path).Options, @"StringFormat=(?:\{\})?([^,]+)\}$");
            var text = new TextBox();
            text.SetBinding(TextBox.TextProperty, new Binding(path)
            {
                Source = stick,
                Mode = BindingMode.TwoWay,
                UpdateSourceTrigger = UpdateSourceTrigger.LostFocus,
                StringFormat = format.Success ? format.Groups[1].Value : null,
            });
            Assert.Equal("2.3", text.Text);

            // A number typed with more digits is kept as it was typed.
            text.Text = "2.345";
            text.GetBindingExpression(TextBox.TextProperty).UpdateSource();
            Assert.Equal(2.345, property.GetValue(stick));
        });

        /// <summary>A box shows the decimals its slider sets and its setting
        /// keeps. These six showed a rounded number, another one than was
        /// stored. A whole number still reads as one.</summary>
        [Theory]
        [InlineData("SteerStickDeadZone")]
        [InlineData("ParamReverseMultiplier")]
        [InlineData("ParamRangeOuterPercent")]
        [InlineData("ParamAntiDeadzonePercent")]
        [InlineData("ParamStickDeadZoneInnerPercent")]
        [InlineData("MouseSensitivity")]
        public void ABoxShowsTheDecimalsItsSliderSets(string name) => RunSta(() =>
        {
            var boxes = Boxes().Where(box => box.Path.Split('.').Last() == name).ToArray();
            Assert.NotEmpty(boxes);
            foreach (var box in boxes)
            {
                string format = Regex.Match(box.Options, @"StringFormat=(?:\{\})?(\{[^}]*\}|[^,}]+)").Groups[1].Value;
                Assert.NotEqual("", format);
                foreach (var (value, shown) in new[] { (12.4, "12.4"), (1.25, "1.25"), (12.0, "12") })
                {
                    var text = new TextBox();
                    text.SetBinding(TextBox.TextProperty, new Binding { Source = value, Mode = BindingMode.OneTime, StringFormat = format });
                    Assert.Equal((format, shown), (format, text.Text));
                }
            }
        });

        private static void RunSta(Action body)
        {
            Exception failure = null;
            var t = new Thread(() =>
            {
                try { body(); }
                catch (Exception ex) { failure = ex; }
            });
            t.SetApartmentState(ApartmentState.STA);
            t.IsBackground = true;
            t.Start();
            Assert.True(t.Join(30000), "STA test body timed out");
            if (failure != null) throw failure;
        }
    }
}
