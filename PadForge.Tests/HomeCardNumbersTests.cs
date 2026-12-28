using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using PadForge.ViewModels;
using PadForge.Views;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>A controller card's place on Home as a screen reader reads
    /// it, "1 of 4": the cards count, and the Add Controller tile does while
    /// it shows. Read from the page's own list through its automation peers,
    /// the way a screen reader asks for it.</summary>
    [Collection("WpfApplicationSingleton")]
    public class HomeCardNumbersTests
    {
        /// <summary>The place and the count of each card, and those of the
        /// Add Controller tile.</summary>
        private static (List<(int Place, int Count)> Cards, (int Place, int Count) Tile) Read(ItemsControl list)
        {
            AutomationPeer peer = UIElementAutomationPeer.CreatePeerForElement(list);
            peer.ResetChildrenCache();
            var cards = new List<(int Place, int Count)>();
            (int Place, int Count) tile = default;
            foreach (ItemAutomationPeer entry in peer.GetChildren().OfType<ItemAutomationPeer>())
            {
                (int Place, int Count) read = (entry.GetPositionInSet(), entry.GetSizeOfSet());
                if (entry.Item is SlotSummary) cards.Add(read);
                else tile = read;
            }
            return (cards, tile);
        }

        private static List<(int Place, int Count)> Numbered(int cards, int count)
        {
            var numbers = new List<(int Place, int Count)>();
            for (int place = 1; place <= cards; place++) numbers.Add((place, count));
            return numbers;
        }

        /// <summary>With all 16 controllers made the tile is hidden, and the
        /// first card is 1 of 16. WPF counts the hidden items of a list as
        /// well, and that card read as "1 of 17".</summary>
        [Fact]
        public void TheCards_CountTheAddControllerTile_OnlyWhileItShows()
        {
            PageRenderDumpPages.WithApp((app, dispatcher) =>
            {
                var dash = new DashboardViewModel { RemoteLink = new SettingsViewModel() };
                dash.RefreshActiveSlots(new[] { 0, 1, 2 }, canAddMore: true);
                var page = new HomePage { DataContext = dash };
                var ground = new Border { Child = page };
                void Lay()
                {
                    ground.Measure(new Size(1176, 760));
                    ground.Arrange(new Rect(0, 0, 1176, 760));
                    ground.UpdateLayout();
                }
                void Make(int controllers, bool canAddMore)
                {
                    dash.RefreshActiveSlots(Enumerable.Range(0, controllers).ToList(), canAddMore);
                    Lay();
                }
                Lay();
                PageRenderDump.Settle(dispatcher);
                Lay();

                // Three controllers: the tile is the fourth of four.
                var list = (ItemsControl)page.FindName("SlotsItemsControl");
                var tile = (UIElement)list.Items[list.Items.Count - 1];
                Assert.Equal(Visibility.Visible, tile.Visibility);
                Assert.Equal(Numbered(3, 4), Read(list).Cards);
                Assert.Equal((4, 4), Read(list).Tile);

                // Every controller made: the tile is hidden, and is still
                // the list's last item.
                Make(16, canAddMore: false);
                Assert.Equal(Visibility.Collapsed, tile.Visibility);
                Assert.Same(tile, list.Items[16]);
                Assert.Equal(Numbered(16, 16), Read(list).Cards);

                // One deleted: the tile is back and counts again.
                Make(15, canAddMore: true);
                Assert.Equal(Visibility.Visible, tile.Visibility);
                Assert.Equal(Numbered(15, 16), Read(list).Cards);
                Assert.Equal((16, 16), Read(list).Tile);

                // The tile goes and comes back over the same cards.
                dash.ShowAddController = false;
                Assert.Equal(Numbered(15, 15), Read(list).Cards);
                dash.ShowAddController = true;
                Assert.Equal(Numbered(15, 16), Read(list).Cards);
                Assert.Equal((16, 16), Read(list).Tile);
                ground.Child = null;
            }, TimeSpan.FromMinutes(2), "The test of Home's card numbers timed out.");
        }
    }
}
