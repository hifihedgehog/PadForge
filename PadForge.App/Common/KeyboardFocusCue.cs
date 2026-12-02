using System.Windows;
using System.Windows.Input;

namespace PadForge.Common
{
    /// <summary>
    /// Whether the keyboard put the focus on an element, for the rings,
    /// edges and reveals a button shows for a keyboard user. A click gives a
    /// WPF button the keyboard focus too, so a style that drew on
    /// IsKeyboardFocused left a mouse user a ring meant for the keyboard
    /// until the focus moved (a mapping row's Options chevron, tutorial 08b
    /// on 6.1). <see cref="ShownProperty"/> is true while an element holds
    /// the keyboard focus that a key, or code acting on a key, gave it,
    /// read the way the popups read it (<see cref="KeyboardPopup.FromKeyboard"/>).
    /// It is the rule WPF's own focus visual follows. A text field keeps
    /// IsKeyboardFocused, since a click there starts the typing.
    /// </summary>
    public static class KeyboardFocusCue
    {
        public static readonly DependencyProperty ShownProperty = DependencyProperty.RegisterAttached(
            "Shown", typeof(bool), typeof(KeyboardFocusCue), new PropertyMetadata(false));

        public static bool GetShown(DependencyObject element) => (bool)element.GetValue(ShownProperty);

        public static void SetShown(DependencyObject element, bool value) => element.SetValue(ShownProperty, value);

        /// <summary>Follows every element's keyboard focus. A style that
        /// reads the property loads it, which runs this.</summary>
        static KeyboardFocusCue()
        {
            EventManager.RegisterClassHandler(typeof(UIElement), Keyboard.GotKeyboardFocusEvent,
                new KeyboardFocusChangedEventHandler(OnGotKeyboardFocus), handledEventsToo: true);
            EventManager.RegisterClassHandler(typeof(UIElement), Keyboard.LostKeyboardFocusEvent,
                new KeyboardFocusChangedEventHandler(OnLostKeyboardFocus), handledEventsToo: true);
        }

        private static void OnGotKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
        {
            if (ReferenceEquals(sender, e.NewFocus) && sender is DependencyObject element && KeyboardPopup.FromKeyboard)
                SetShown(element, true);
        }

        private static void OnLostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
        {
            if (ReferenceEquals(sender, e.OldFocus) && sender is DependencyObject element && GetShown(element))
                element.ClearValue(ShownProperty);
        }
    }
}
