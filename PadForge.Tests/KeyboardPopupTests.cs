using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Markup;
using PadForge.Common;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>The keys of a flyout. Nothing here is shown.</summary>
    [Collection("WpfApplicationSingleton")]
    public class KeyboardPopupTests
    {
        /// <summary>A drop-down list that opens in no window. WPF keeps one
        /// closed until it is loaded.</summary>
        private sealed class UnshownList : ComboBox
        {
            static UnshownList() => IsDropDownOpenProperty.OverrideMetadata(typeof(UnshownList),
                new FrameworkPropertyMetadata(false, null, (_, open) => open));
        }

        /// <summary>Escape in an open drop-down list of a flyout is the list's,
        /// which closes. With the list closed it closes the flyout.</summary>
        [Fact]
        public void Escape_InAnOpenList_LeavesTheFlyout() => PageRenderDumpPages.WithApp((_, _) =>
        {
            var list = new UnshownList
            {
                Template = (ControlTemplate)XamlReader.Parse("""
                    <ControlTemplate TargetType="ComboBox" xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                                     xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
                        <Popup x:Name="List"><Button x:Name="Item"/></Popup>
                    </ControlTemplate>
                    """),
            };
            var beside = new Button();
            var content = new StackPanel { Children = { list, beside } };
            KeyboardPopup.Wire(new Popup(), beside, content);
            Assert.True(list.ApplyTemplate());
            var item = (Button)list.Template.FindName("Item", list);
            using var window = new HwndSource(new HwndSourceParameters("PadForge.Tests.KeyboardPopup") { WindowStyle = 0 });

            bool Taken(UIElement on)
            {
                var escape = new KeyEventArgs(Keyboard.PrimaryDevice, window, 0, Key.Escape) { RoutedEvent = Keyboard.PreviewKeyDownEvent };
                on.RaiseEvent(escape);
                return escape.Handled;
            }
            Assert.True(Taken(list));
            Assert.True(Taken(beside));
            list.IsDropDownOpen = true;
            Assert.True(list.IsDropDownOpen);
            Assert.False(Taken(list));
            Assert.False(Taken(item));
            Assert.True(Taken(beside));
            list.IsDropDownOpen = false;
            Assert.True(Taken(list));
        }, System.TimeSpan.FromMinutes(2), "the test of a flyout's keys timed out");
    }
}
