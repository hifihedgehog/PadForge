using System;
using System.Globalization;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Input;
using PadForge.Common;
using PadForge.Converters;
using PadForge.ViewModels;
using PadForge.Views;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>
    /// A comma typed or pasted into a decimal number's box is its decimal
    /// point (DecimalComma). The boxes read numbers as en-US does in every
    /// language, so a typed "0,5" was read as 5.
    ///
    /// <para>Every test has a real TextBox with a real binding. A character
    /// goes in through TextCompositionManager, as WPF sends a typed one, and a
    /// paste is the event the editor raises, without the clipboard. WPF
    /// elements demand STA, so the bodies run on a thread of their own and
    /// rethrow.</para>
    /// </summary>
    public class DecimalCommaTests
    {
        private sealed class Numbers
        {
            public double Curve { get; set; } = 9;
            public float Gain { get; set; } = 9;
            public decimal Price { get; set; } = 9;
            public double? Rate { get; set; } = 9;
            public int Count { get; set; } = 9;
            public byte Strength { get; set; } = 9;
            public string Name { get; set; } = "9";
            public Numbers Inner { get; set; }
        }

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

        /// <summary>A box bound as the pages bind theirs, with its text
        /// selected, as after a Tab into it.</summary>
        private static TextBox Box(object source, string path, IValueConverter converter = null, string format = null)
        {
            DecimalComma.Start();
            var box = new TextBox();
            box.SetBinding(TextBox.TextProperty, new Binding(path)
            {
                Source = source,
                Mode = BindingMode.TwoWay,
                UpdateSourceTrigger = UpdateSourceTrigger.LostFocus,
                Converter = converter,
                StringFormat = format,
            });
            box.SelectAll();
            return box;
        }

        private static void TypeIn(TextBox box, string characters)
        {
            foreach (char character in characters)
                TextCompositionManager.StartComposition(new TextComposition(InputManager.Current, box, character.ToString()));
        }

        /// <summary>The editor's paste: it raises the event and puts the text
        /// the event then holds over the selection (dotnet/wpf
        /// TextEditorCopyPaste._DoPaste).</summary>
        private static void Paste(TextBox box, string text)
        {
            var e = new DataObjectPastingEventArgs(new DataObject(DataFormats.UnicodeText, text), false, DataFormats.UnicodeText);
            box.RaiseEvent(e);
            box.SelectedText = (string)e.DataObject.GetData(e.FormatToApply);
        }

        /// <summary>What the binding does when the box loses focus.</summary>
        private static void Leave(TextBox box) => box.GetBindingExpression(TextBox.TextProperty).UpdateSource();

        [Theory]
        [InlineData("en-US")]
        [InlineData("de-DE")]
        [InlineData("fr-FR")]
        [InlineData("pl-PL")]
        public void ATypedComma_IsTheDecimalPoint_InEveryRegion(string region) => RunSta(() =>
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(region);
            var numbers = new Numbers();
            foreach (string path in new[] { nameof(Numbers.Curve), nameof(Numbers.Gain), nameof(Numbers.Price), nameof(Numbers.Rate) })
            {
                TextBox box = Box(numbers, path);
                Assert.Equal("9", box.Text);
                TypeIn(box, "0,5");
                Assert.Equal("0.5", box.Text);
                Leave(box);
            }
            Assert.Equal(0.5, numbers.Curve);
            Assert.Equal(0.5f, numbers.Gain);
            Assert.Equal(0.5m, numbers.Price);
            Assert.Equal(0.5, numbers.Rate);
        });

        [Theory]
        [InlineData("0,25", "0.25", 0.25)]
        [InlineData("0,125", "0.125", 0.125)]
        [InlineData("0.25", "0.25", 0.25)]
        [InlineData("1,000", "1,000", 1000.0)]
        public void APastedComma_IsTheDecimalPoint_UnlessItGroupsThousands(string text, string shown, double value) => RunSta(() =>
        {
            var numbers = new Numbers();
            TextBox box = Box(numbers, nameof(Numbers.Curve));
            Paste(box, text);
            Assert.Equal(shown, box.Text);
            Leave(box);
            Assert.Equal(value, numbers.Curve);
        });

        [Theory]
        [InlineData(",", ".")]
        [InlineData("0,5", "0.5")]
        [InlineData("-1,5", "-1.5")]
        [InlineData(",125", ".125")]
        [InlineData("1234,567", "1234.567")]
        [InlineData("1,5e3", "1.5e3")]
        [InlineData(" 2,75\r\n", " 2.75\r\n")]
        // A grouped thousand, a point beside the comma, two commas, no comma.
        [InlineData("100,000", "100,000")]
        [InlineData("-12,345", "-12,345")]
        [InlineData("1,234.5", "1,234.5")]
        [InlineData("1.234,5", "1.234,5")]
        [InlineData("1,2,3", "1,2,3")]
        [InlineData("0.5", "0.5")]
        [InlineData("", "")]
        [InlineData(null, null)]
        public void WhichCommaIsAPoint(string text, string read) => Assert.Equal(read, DecimalComma.WithPoint(text));

        [Fact]
        public void TheSelection_IsReplaced() => RunSta(() =>
        {
            var numbers = new Numbers { Curve = 1.25 };
            TextBox box = Box(numbers, nameof(Numbers.Curve));
            box.Select(1, 3);
            TypeIn(box, ",5");
            Assert.Equal("1.5", box.Text);
            box.Select(1, 2);
            Paste(box, ",75");
            Assert.Equal("1.75", box.Text);
            Leave(box);
            Assert.Equal(1.75, numbers.Curve);
        });

        /// <summary>The bound property decides: at the end of a longer path,
        /// behind a converter, and on the slider beside the box.</summary>
        [Fact]
        public void TheBoundPropertyDecides_WhereverItIs() => RunSta(() =>
        {
            var numbers = new Numbers { Inner = new Numbers() };
            TextBox box = Box(numbers, nameof(Numbers.Inner) + "." + nameof(Numbers.Curve));
            TypeIn(box, "2,5");
            Leave(box);
            Assert.Equal(2.5, numbers.Inner.Curve);

            box = Box(numbers, nameof(Numbers.Curve), new FractionToPercentConverter(), "{0:0.#}");
            TypeIn(box, "12,5");
            Leave(box);
            Assert.Equal(0.125, numbers.Curve);

            var slider = new Slider { Maximum = 10 };
            box = Box(slider, nameof(Slider.Value));
            TypeIn(box, "0,5");
            Leave(box);
            Assert.Equal(0.5, slider.Value);
        });

        /// <summary>An adaptive trigger's range and strength are bytes typed
        /// as a percent (BytePercentConverter), so their bound property is no
        /// decimal and their box is one. The converter reads "12,5" as no
        /// number, which would leave the setting as it was.</summary>
        [Fact]
        public void APercentOfAByte_TakesTheComma() => RunSta(() =>
        {
            foreach (Action<TextBox, string> enter in new Action<TextBox, string>[] { TypeIn, Paste })
            {
                var numbers = new Numbers();
                TextBox box = Box(numbers, nameof(Numbers.Strength), new BytePercentConverter());
                enter(box, "12,5");
                Assert.Equal("12.5", box.Text);
                Leave(box);
                Assert.Equal(32, numbers.Strength);
                Assert.Equal("13", box.Text);
            }
        });

        /// <summary>A clipboard that has text and fails to give it: another
        /// program took it away, or there is no memory for it.</summary>
        private sealed class FailingClipboard(Exception failure) : IDataObject
        {
            public int Asked;
            private object Fail() { Asked++; throw failure; }
            public object GetData(string format) => Fail();
            public object GetData(Type format) => Fail();
            public object GetData(string format, bool autoConvert) => Fail();
            public bool GetDataPresent(string format) => true;
            public bool GetDataPresent(Type format) => true;
            public bool GetDataPresent(string format, bool autoConvert) => true;
            public string[] GetFormats() => new[] { DataFormats.UnicodeText };
            public string[] GetFormats(bool autoConvert) => GetFormats();
            public void SetData(object data) { }
            public void SetData(string format, object data) { }
            public void SetData(Type format, object data) { }
            public void SetData(string format, object data, bool autoConvert) { }
        }

        /// <summary>A paste whose text cannot be read stays as it is, and WPF
        /// then pastes nothing, by the same two exceptions (dotnet/wpf
        /// TextEditorCopyPaste.GetPasteData). It does not end in the crash
        /// handler.</summary>
        [Theory]
        [InlineData(typeof(COMException))]
        [InlineData(typeof(OutOfMemoryException))]
        public void APasteWhoseTextCannotBeRead_StaysAsItIs(Type failure) => RunSta(() =>
        {
            TextBox box = Box(new Numbers(), nameof(Numbers.Curve));
            var clipboard = new FailingClipboard((Exception)Activator.CreateInstance(failure));
            var e = new DataObjectPastingEventArgs(clipboard, false, DataFormats.UnicodeText);
            box.RaiseEvent(e);
            Assert.Equal(1, clipboard.Asked);
            Assert.Same(clipboard, e.DataObject);
            Assert.False(e.CommandCancelled);
            Assert.Equal("9", box.Text);
        });

        /// <summary>Text, a whole number, a box with no binding and WPF-UI's
        /// NumberBox. Travel to Full Lock's counts read the notation of
        /// Windows themselves, and what keeps them out is that they are bound
        /// as text.</summary>
        [Fact]
        public void EveryOtherBox_KeepsItsComma() => RunSta(() =>
        {
            var numbers = new Numbers();
            foreach (TextBox box in new[] { Box(numbers, nameof(Numbers.Name)), Box(numbers, nameof(Numbers.Count)), new TextBox() })
            {
                TypeIn(box, "1,5");
                Assert.Equal("1,5", box.Text);
                box.SelectAll();
                Paste(box, "0,25");
                Assert.Equal("0,25", box.Text);
            }
            var number = new Wpf.Ui.Controls.NumberBox();
            TypeIn(number, "1,5");
            Assert.Equal("1,5", number.Text);
            Assert.Equal(typeof(string), typeof(MappingItem).GetProperty(nameof(MappingItem.ParamTravelCountsText)).PropertyType);
            Assert.Equal(typeof(string), typeof(MappingSourceItem).GetProperty(nameof(MappingSourceItem.ParamTravelCountsText)).PropertyType);
        });

        /// <summary>The point goes in as a typed character does. It counts
        /// toward the length limit, one Undo takes the typing back, a
        /// read-only box takes none, and a page that refuses the comma gets
        /// no point.</summary>
        [Fact]
        public void TheBoxesOwnRules_Hold() => RunSta(() =>
        {
            TextBox box = Box(new Numbers(), nameof(Numbers.Curve));
            // WPF keeps nothing to undo before a box has its template
            // (dotnet/wpf ChangeBlockUndoRecord).
            box.Template = new ControlTemplate(typeof(TextBox)) { VisualTree = new FrameworkElementFactory(typeof(Decorator), "PART_ContentHost") };
            box.Measure(new Size(100, 30));
            box.Arrange(new Rect(0, 0, 100, 30));
            box.MaxLength = 3;
            TypeIn(box, "0,55");
            Assert.Equal("0.5", box.Text);
            Assert.True(box.Undo());
            Assert.Equal("9", box.Text);

            box = Box(new Numbers(), nameof(Numbers.Curve));
            box.IsReadOnly = true;
            TypeIn(box, "0,5");
            Assert.Equal("9", box.Text);

            box = Box(new Numbers(), nameof(Numbers.Curve));
            var page = new StackPanel();
            page.Children.Add(box);
            page.PreviewTextInput += (_, e) => e.Handled = e.Text == ",";
            TypeIn(box, "0,5");
            Assert.Equal("05", box.Text);
        });

        /// <summary>An input method shows its text in the box while it is
        /// composed, and the point takes the place of that text. The
        /// composition is made as WPF's TextStore makes one that ends
        /// (dotnet/wpf TextStore.RaiseCompositionEvents).</summary>
        [Fact]
        public void AnInputMethodsComma_IsReplacedWhereItStands() => RunSta(() =>
        {
            var numbers = new Numbers();
            TextBox box = Box(numbers, nameof(Numbers.Curve));
            box.Text = "0,";
            box.CaretIndex = 2;
            TextCompositionManager.CompleteComposition(EndedComposition(box, start: 1, ","));
            Assert.Equal("0.", box.Text);
            Assert.Equal(2, box.CaretIndex);
            TypeIn(box, "5");
            Leave(box);
            Assert.Equal(0.5, numbers.Curve);
        });

        private static FrameworkTextComposition EndedComposition(TextBox box, int start, string text)
        {
            const BindingFlags any = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            object container = typeof(TextBoxBase).GetProperty("TextContainer", any).GetValue(box);
            MethodInfo pointer = container.GetType().GetInterface("ITextContainer").GetMethod("CreatePointerAtOffset");
            object At(int offset) => pointer.Invoke(container, new object[] { offset, LogicalDirection.Forward });
            var composition = (FrameworkTextComposition)Activator.CreateInstance(typeof(FrameworkTextComposition), any, null,
                new object[] { InputManager.Current, box, null }, null);
            typeof(FrameworkTextComposition).GetMethod("SetResultPositions", any)
                .Invoke(composition, new object[] { At(start), At(start + text.Length), text });
            PropertyInfo stage = typeof(TextComposition).GetProperty("Stage", any);
            stage.SetValue(composition, Enum.Parse(stage.PropertyType, "Started"));
            return composition;
        }

        /// <summary>The app listens from startup on: the class that keeps the
        /// numbers of every language in one notation starts this one.</summary>
        [Fact]
        public void TheLanguageClass_StartsIt()
        {
            string source = OffLimitsSource.Read("PadForge.App/Common/UiLanguage.cs");
            int start = source.IndexOf("internal static void Start()", StringComparison.Ordinal);
            Assert.True(start >= 0);
            Assert.Contains("DecimalComma.Start();", source.Substring(start, source.IndexOf("Apply();", start, StringComparison.Ordinal) - start));
        }
    }
}
