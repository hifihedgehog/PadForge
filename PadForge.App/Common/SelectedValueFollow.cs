using System.Collections.Specialized;
using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Data;

namespace PadForge.Common
{
    /// <summary>
    /// Keeps a picker on the value its source holds when its list changes.
    /// A selector given a value its list lacks shows nothing, and when the
    /// list later holds the value it does not look again: its binding
    /// pushes nothing new, since the source never changed. A mapping row's
    /// Mode picker, moved from Left Stick X's row to Right Trigger's, took
    /// Rapid Trigger while it still had Left Stick X's list, which has no
    /// Rapid Trigger, and stayed blank under Right Trigger's list (seen in
    /// the 6.1.0 screenshot mapping-rapid-trigger, the row's Distance line
    /// showing). With <see cref="FollowsSourceProperty"/> set, each change of
    /// the list reads the value from the source again while nothing is
    /// selected.
    /// </summary>
    public static class SelectedValueFollow
    {
        public static readonly DependencyProperty FollowsSourceProperty = DependencyProperty.RegisterAttached(
            "FollowsSource", typeof(bool), typeof(SelectedValueFollow),
            new PropertyMetadata(false, OnFollowsSourceChanged));

        public static bool GetFollowsSource(DependencyObject element) => (bool)element.GetValue(FollowsSourceProperty);

        public static void SetFollowsSource(DependencyObject element, bool value) => element.SetValue(FollowsSourceProperty, value);

        private static readonly DependencyProperty HandlerProperty = DependencyProperty.RegisterAttached(
            "Handler", typeof(NotifyCollectionChangedEventHandler), typeof(SelectedValueFollow));

        private static void OnFollowsSourceChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is not Selector selector) return;
            // The selector's own list lives as long as the selector, so the
            // handler holds nothing past it.
            INotifyCollectionChanged items = selector.Items;
            if (selector.GetValue(HandlerProperty) is NotifyCollectionChangedEventHandler old)
                items.CollectionChanged -= old;
            if (!(bool)e.NewValue) return;
            NotifyCollectionChangedEventHandler handler = (_, _) => Follow(selector);
            selector.SetValue(HandlerProperty, handler);
            items.CollectionChanged += handler;
        }

        /// <summary>Reads the bound value from the source again while the
        /// selector shows nothing. The selector has handled the change of its
        /// list by then: it hears its list's changes first, from when it was
        /// made.</summary>
        internal static void Follow(Selector selector)
        {
            if (selector.SelectedItem != null) return;
            BindingOperations.GetBindingExpression(selector, Selector.SelectedValueProperty)?.UpdateTarget();
        }
    }
}
