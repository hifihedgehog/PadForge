using System.Windows;
using System.Windows.Input;
using PadForge.Common.Input;

namespace PadForge.Common
{
    /// <summary>
    /// The second wall behind ProgramInputGate (#600): a control that gives a
    /// program or another device a right ignores a click, a turn of the wheel
    /// or a key that PadForge itself sent while a program or a device far from
    /// this PC may stand behind it (ProgramInputGate.RefusesOwnOutputNow).
    /// PadForge stamps its own output (InputHookManager.OutputTag), and Windows
    /// hands a message's stamp to the thread that handles it
    /// (GetMessageExtraInfo). WPF raises a mouse or key event while it handles
    /// that message, so the stamp read in the event is the event's own. A touch
    /// has no stamp, and WPF makes its mouse events by itself. Those carry a
    /// stylus device. A character has none either, and a letter picks an entry
    /// of a drop-down. So no character counts then, whoever typed it.
    ///
    /// <para>Set on the answers to a question, on the request card and on the
    /// pages, and on what Remote Play's page lets a device do. A press and a
    /// release are each checked, so neither half of a click can come from
    /// PadForge.</para>
    /// </summary>
    public static class OwnOutputGuard
    {
        public static readonly DependencyProperty RefusesProperty = DependencyProperty.RegisterAttached(
            "Refuses", typeof(bool), typeof(OwnOutputGuard), new PropertyMetadata(false, OnRefusesChanged));

        public static bool GetRefuses(DependencyObject element) => (bool)element.GetValue(RefusesProperty);

        public static void SetRefuses(DependencyObject element, bool value) => element.SetValue(RefusesProperty, value);

        private static void OnRefusesChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is not UIElement element) return;
            element.PreviewMouseDown -= OnInput;
            element.PreviewMouseUp -= OnInput;
            element.PreviewMouseWheel -= OnInput;
            element.PreviewKeyDown -= OnInput;
            element.PreviewKeyUp -= OnInput;
            element.PreviewTextInput -= OnText;
            if (e.NewValue is not true) return;
            element.PreviewMouseDown += OnInput;
            element.PreviewMouseUp += OnInput;
            // The wheel turns a drop-down's pick.
            element.PreviewMouseWheel += OnInput;
            element.PreviewKeyDown += OnInput;
            element.PreviewKeyUp += OnInput;
            element.PreviewTextInput += OnText;
        }

        private static void OnInput(object sender, InputEventArgs e)
        {
            if (ProgramInputGate.RefusesOwnOutputNow(touched: e is MouseEventArgs { StylusDevice: not null })) e.Handled = true;
        }

        private static void OnText(object sender, TextCompositionEventArgs e)
        {
            if (ProgramInputGate.RefusesTextNow) e.Handled = true;
        }
    }
}
