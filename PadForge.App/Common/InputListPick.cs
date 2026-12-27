using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;

namespace PadForge.Common
{
    /// <summary>Holds inputs that a list picks and a Record button beside it
    /// records.</summary>
    internal interface IRecordedInputs
    {
        /// <summary>Ends the recording for the input that
        /// <paramref name="picker"/>'s list sets, when one waits for a
        /// press. <paramref name="picker"/> is the property the list is bound
        /// to, or the list's own name in a window that binds none.</summary>
        void EndRecording(string picker);
    }

    /// <summary>
    /// A pick in a list of inputs, or in the list of an input's directions,
    /// ends the recording for the input it sets, and the next press replaces
    /// nothing. The setters do that for a pick that changes the input. A pick
    /// of the entry the list already shows changes nothing, so WPF raises
    /// nothing for it and no setter runs (dotnet/wpf
    /// ComboBox.NotifyComboBoxItemMouseUp and KeyboardCloseDropDown), and the
    /// next press would replace what the user has just picked. So the item
    /// itself says it was picked.
    /// </summary>
    internal static class InputListPick
    {
        private static bool _started;

        /// <summary>Listens to every list from here on.</summary>
        internal static void Start()
        {
            if (_started) return;
            _started = true;
            EventManager.RegisterClassHandler(typeof(ComboBoxItem), UIElement.MouseLeftButtonUpEvent,
                new MouseButtonEventHandler((item, _) => Picked((ComboBoxItem)item)));
            EventManager.RegisterClassHandler(typeof(ComboBoxItem), UIElement.KeyDownEvent,
                new KeyEventHandler((item, e) => { if (e.Key == Key.Enter) Picked((ComboBoxItem)item); }));
        }

        private static void Picked(ComboBoxItem item)
        {
            if (ItemsControl.ItemsControlFromItemContainer(item) is not ComboBox list) return;
            var set = list.GetBindingExpression(Selector.SelectedItemProperty) ?? list.GetBindingExpression(Selector.SelectedValueProperty)
                ?? list.GetBindingExpression(Selector.SelectedIndexProperty);
            if (set != null) (set.ResolvedSource as IRecordedInputs)?.EndRecording(set.ResolvedSourcePropertyName);
            else (Window.GetWindow(list) as IRecordedInputs)?.EndRecording(list.Name);
        }
    }
}
