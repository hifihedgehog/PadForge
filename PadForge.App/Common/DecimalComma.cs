using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Input;
using PadForge.Converters;

namespace PadForge.Common
{
    /// <summary>
    /// Takes a comma typed or pasted into a decimal number's box as the
    /// decimal point.
    ///
    /// <para>The boxes read and write numbers the en-US way in every language
    /// (<see cref="UiLanguage"/>). A comma groups thousands there, so a typed
    /// "0,5" was read as 5. German, French, Polish and many other languages
    /// write the decimal comma, and the decimal key of a number pad types it
    /// on their keyboards.</para>
    ///
    /// <para>A box takes part when its Text is bound to a double, a float or
    /// a decimal, or shows a byte as a percent
    /// (<see cref="BytePercentConverter"/>), which is typed as a decimal
    /// too. Text, names and whole numbers keep their commas. Two kinds
    /// of number box stay out because they read the notation Windows is set
    /// to: Travel to Full Lock's counts, which are bound as text
    /// (MouseTravelLine.ParseCounts), and WPF-UI's NumberBox, which binds its
    /// Value and not its Text.</para>
    ///
    /// <para>The point arrives the way the comma did, as typed text or as the
    /// paste. The selection, the length limit, undo and a read-only box work
    /// as they do for any other character.</para>
    /// </summary>
    internal static class DecimalComma
    {
        /// <summary>One to three digits, a comma and three more: a grouped
        /// thousand. A whole part of 0 groups nothing.</summary>
        private static readonly Regex Thousands = new(@"^\s*[+-]?[1-9][0-9]{0,2},[0-9]{3}\s*$", RegexOptions.CultureInvariant);

        private static bool _started;

        /// <summary>Listens to every TextBox from here on. Called once, from
        /// <see cref="UiLanguage.Start"/>.</summary>
        internal static void Start()
        {
            if (_started) return;
            _started = true;
            EventManager.RegisterClassHandler(typeof(TextBox), UIElement.PreviewTextInputEvent, new TextCompositionEventHandler(OnTyped));
            EventManager.RegisterClassHandler(typeof(TextBox), DataObject.PastingEvent, new DataObjectPastingEventHandler(OnPasting));
        }

        /// <summary>Types the point in place of the comma. A page that
        /// refuses what is typed (<see cref="OwnOutputGuard"/>) has refused
        /// the comma before it gets here.</summary>
        private static void OnTyped(object sender, TextCompositionEventArgs e)
        {
            var box = (TextBox)sender;
            string read = WithPoint(e.Text);
            if (read == e.Text || !ReadsADecimal(box)) return;
            // An input method's text has its own range in the box, where it
            // was shown while it was composed. The editor would write there
            // (dotnet/wpf TextStore.UpdateCompositionText), so the point goes
            // there too, and WPF then keeps the box as it is
            // (TextStore.RaiseCompositionEvents).
            if (e.TextComposition is FrameworkTextComposition composed) box.Select(composed.ResultOffset, composed.ResultLength);
            e.Handled = true;
            TextCompositionManager.StartComposition(new TextComposition(InputManager.Current, box, read));
        }

        private static void OnPasting(object sender, DataObjectPastingEventArgs e)
        {
            if (!ReadsADecimal((TextBox)sender)) return;
            string text;
            // A clipboard that fails to give its text pastes nothing, as in
            // the editor itself (dotnet/wpf TextEditorCopyPaste.GetPasteData).
            try { text = e.DataObject.GetData(DataFormats.UnicodeText, true) as string; }
            catch (ExternalException) { return; }
            catch (OutOfMemoryException) { return; }
            string read = WithPoint(text);
            if (read != text) e.DataObject = new DataObject(DataFormats.UnicodeText, read);
        }

        /// <summary>True when what is typed into the box goes to a double, a
        /// float or a decimal, nullable or not, or is a percent that
        /// <see cref="BytePercentConverter"/> reads as a double.</summary>
        internal static bool ReadsADecimal(TextBox box)
        {
            BindingExpression binding = box.GetBindingExpression(TextBox.TextProperty);
            if (binding?.ResolvedSource is not object source || binding.ResolvedSourcePropertyName is not string name) return false;
            if (binding.ParentBinding.Converter is BytePercentConverter) return true;
            Type type = TypeDescriptor.GetProperties(source)[name]?.PropertyType;
            if (type == null) return false;
            type = Nullable.GetUnderlyingType(type) ?? type;
            return type == typeof(double) || type == typeof(float) || type == typeof(decimal);
        }

        /// <summary>The text with its comma as the decimal point: "0,5" and
        /// "0,125" become "0.5" and "0.125". Text with a point or with a
        /// second comma stays as it is, and so does a grouped thousand such
        /// as "1,000".</summary>
        internal static string WithPoint(string text)
        {
            int comma = text == null ? -1 : text.IndexOf(',');
            if (comma < 0 || text.IndexOf(',', comma + 1) >= 0 || text.Contains('.') || Thousands.IsMatch(text)) return text;
            return text.Replace(',', '.');
        }
    }
}
