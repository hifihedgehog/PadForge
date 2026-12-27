using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using PadForge.Engine;
using PadForge.Engine.Data;

namespace PadForge.Common
{
    /// <summary>
    /// Space, Enter and Escape where a key is recorded. A click on a button
    /// that records leaves the keyboard's focus there, and Space and Enter
    /// click the button that has it (dotnet/wpf ButtonBase.OnKeyDown and
    /// OnKeyUp). In a dialog, Enter and Escape click the default and the cancel
    /// button wherever the focus is (dotnet/wpf AccessKeyManager.OnKeyDown).
    /// While a recording hears the keys of a keyboard the three are inputs and
    /// click nothing: Enter would end the recording, Space, let go after it was
    /// recorded, would start it again, and Escape would close the dialog. While
    /// a recording hears no key they do what they do at any other time.
    /// </summary>
    public static class RecordedKeys
    {
        /// <summary>Set on a button that records, and on a dialog with such a
        /// button.</summary>
        public static readonly DependencyProperty AreInputsProperty = DependencyProperty.RegisterAttached(
            "AreInputs", typeof(bool), typeof(RecordedKeys), new PropertyMetadata(false, OnAreInputsChanged));

        public static bool GetAreInputs(DependencyObject element) => (bool)element.GetValue(AreInputsProperty);

        public static void SetAreInputs(DependencyObject element, bool value) => element.SetValue(AreInputsProperty, value);

        /// <summary>How long a key's message can wait, in milliseconds. A
        /// recorder reads the keyboard itself, so its look can take a press and
        /// end the recording before the window hears of it.</summary>
        private const uint LateMs = 1000;

        private static object s_recording;
        private static uint s_ended;
        private static bool s_isInput;

        /// <summary>A recording starts that hears the keys of the keyboards
        /// among <paramref name="devices"/>. One runs at a time.</summary>
        internal static void Start(object recording, IEnumerable<UserDevice> devices)
            => s_recording = devices.Any(device => device.CapType is InputDeviceType.Keyboard or InputDeviceType.AnalogKeyboard) ? recording : null;

        /// <summary>The recording is over.</summary>
        internal static void End(object recording)
        {
            if (!ReferenceEquals(s_recording, recording)) return;
            s_recording = null;
            s_ended = GetTickCount();
        }

        private static void OnAreInputsChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is not UIElement element) return;
            element.PreviewKeyDown -= OnKey;
            if (e.NewValue is true) element.PreviewKeyDown += OnKey;
        }

        private static void OnKey(object sender, KeyEventArgs e)
        {
            if (e.Key is Key.Space or Key.Enter or Key.Escape) e.Handled = IsInput(e);
        }

        /// <summary>Whether a press is an input: a recording that hears the keys
        /// runs, or ended by this press.</summary>
        internal static bool IsInput(KeyEventArgs e)
            // A held key repeats, and a repeat is what its press was. A press
            // made before the recording ended was meant for it.
            => s_isInput = s_recording != null || (e.IsRepeat ? s_isInput : s_ended - (uint)e.Timestamp < LateMs);

        /// <summary>The clock of a key's message.</summary>
        [DllImport("kernel32.dll")]
        internal static extern uint GetTickCount();
    }
}
