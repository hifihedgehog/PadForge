using System;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using PadForge.Engine;
using PadForge.Resources.Strings;
using PadForge.ViewModels;
using PadForge.Views;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>
    /// The flat pictures of the Buttons section stand in their picture with
    /// room around them, as the 3D controller does. The 2D pads and the VR
    /// hands filled the picture from edge to edge: the grips of a 2D pad
    /// lay on the picture's lower edge, its triggers and the tops of the VR
    /// hands on its upper edge, under the corner buttons. Each now keeps
    /// the room the 3D view's camera keeps (ControllerModelFraming): 8% of
    /// the height above and below, at least 46 above and 50 below, and 5%
    /// of the width at each side.
    /// </summary>
    [Collection("WpfApplicationSingleton")]
    public class FlatPictureRoomTests
    {
        // Every folder the 2D view draws.
        private static readonly string[] s_pads =
        {
            "XBOX360", "XBOXONE", "XBOXSERIES", "DS3", "DS4", "DualSense", "DUALSENSEEDGE",
            "SWITCHPRO", "SWITCH2PRO", "STEAMDECK", "STEAMCONTROLLER", "STEAMCONTROLLER2",
        };

        // The picture in the owner's window (ControllerModelFramingTests),
        // a smaller window's, one near square, a square one and a tall one.
        private static readonly (double W, double H)[] s_views =
        {
            (1393, 581), (1100, 420), (900, 700), (640, 640), (500, 900),
        };

        private static void Lay(FrameworkElement view, double width, double height)
        {
            var size = new Size(width, height);
            view.Measure(size);
            view.Arrange(new Rect(size));
            view.UpdateLayout();
        }

        /// <summary>Checks that the art stands inside the room and fills it
        /// one way: its height or its width meets the room.</summary>
        private static void StandsInTheRoom(string what, FrameworkElement view, FrameworkElement art, double width, double height)
        {
            Rect at = art.TransformToAncestor(view).TransformBounds(new Rect(art.RenderSize));
            double above = Math.Max(ControllerModelFraming.TopClear, ControllerModelFraming.ClearShare * height);
            double below = Math.Max(ControllerModelFraming.BottomClear, ControllerModelFraming.ClearShare * height);
            double side = ControllerModelFraming.SideShare * width;
            string where = $"{what} in {width} x {height}: the art lies at {at}";
            Assert.True(at.Top >= above - 0.01, where + $", {above:0.##} is kept above it");
            Assert.True(height - at.Bottom >= below - 0.01, where + $", {below:0.##} is kept below it");
            Assert.True(at.Left >= side - 0.01 && width - at.Right >= side - 0.01, where + $", {side:0.##} is kept at each side");
            bool fillsHeight = Math.Abs(at.Height - (height - above - below)) < 0.5;
            bool fillsWidth = Math.Abs(at.Width - (width - 2 * side)) < 0.5;
            Assert.True(fillsHeight || fillsWidth, where + ", and fills neither the room's height nor its width");
            // Centered in the room.
            Assert.Equal(above + (height - above - below - at.Height) / 2, at.Top, 1);
            Assert.Equal(width / 2, at.Left + at.Width / 2, 1);
        }

        [Fact]
        public void EveryTwoDPadStandsInItsPictureWithRoomAroundIt()
        {
            PageRenderDumpPages.WithApp((app, dispatcher) =>
            {
                var build = typeof(ControllerModel2DView).GetMethod("BuildCanvas", BindingFlags.NonPublic | BindingFlags.Instance)!;
                foreach (string pad in s_pads)
                {
                    var view = new ControllerModel2DView();
                    build.Invoke(view, new object[] { pad, null });
                    var art = (FrameworkElement)view.FindName("ModelCanvas");
                    foreach (var (w, h) in s_views)
                    {
                        Lay(view, w, h);
                        StandsInTheRoom(pad, view, art, w, h);
                    }
                }
            }, TimeSpan.FromMinutes(2), "the 2D picture layout test timed out");
        }

        [Fact]
        public void TheVrHandsStandInTheirPictureWithRoomAroundThem()
        {
            PageRenderDumpPages.WithApp((app, dispatcher) =>
            {
                var hands = new VRPreviewView();
                typeof(VRPreviewView).GetMethod("Build", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(hands, null);
                var art = (FrameworkElement)hands.FindName("VrCanvas");
                foreach (var (w, h) in s_views)
                {
                    Lay(hands, w, h);
                    StandsInTheRoom("VR", hands, art, w, h);
                }
            }, TimeSpan.FromMinutes(2), "the VR picture layout test timed out");
        }

        /// <summary>A slot's page with its picture at a width, laid out
        /// in a window no one sees. It rounds to whole pixels, as the
        /// program's own window does.</summary>
        internal static void WithPicture(string profile, bool flat, double width, string language, Action<PadPage, Grid, FrameworkElement> check,
            double height = 720, bool labels = false, VirtualControllerType type = VirtualControllerType.Extended)
        {
            var before = CultureInfo.CurrentUICulture;
            PageRenderDumpPages.WithApp((app, dispatcher) =>
            {
                Window window = null;
                try
                {
                    Strings.ChangeCulture(CultureInfo.GetCultureInfo(language));
                    var slot = new PadViewModel(0) { OutputType = type };
                    typeof(PadViewModel).GetField("_profileId", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(slot, profile);
                    if (labels)
                    {
                        slot.RebuildMappings();
                        foreach (var row in slot.Mappings) row.SourceDescriptor = "Button 1";
                        slot.AnnotationOverlayEnabled = true;
                    }
                    var main = new MainViewModel();
                    main.Settings.Use2DControllerView = flat;
                    var page = new PadPage { DataContext = slot, HorizontalAlignment = HorizontalAlignment.Left };
                    window = new Window
                    {
                        Width = 1500, Height = height, ShowActivated = false, ShowInTaskbar = false,
                        Left = -10000, Top = -10000, Content = page, DataContext = main,
                        UseLayoutRounding = true,
                    };
                    app.MainWindow = window;
                    window.Show();
                    var picture = (Grid)page.FindName("PictureHost");
                    void Settle()
                    {
                        window.UpdateLayout();
                        PageRenderDump.Settle(dispatcher);
                        window.UpdateLayout();
                    }
                    Settle();
                    // The picture takes the width the page leaves it.
                    for (int i = 0; i < 2; i++)
                    {
                        page.Width = width + page.ActualWidth - picture.ActualWidth;
                        Settle();
                    }
                    Assert.Equal(width, picture.ActualWidth, 0);
                    var view = (FrameworkElement)page.FindName(flat ? "ControllerModel2D" : "ControllerModel3D");
                    Assert.True(view.IsVisible, "the picture shows another view");
                    check(page, picture, view);
                }
                finally
                {
                    window?.Close();
                    app.MainWindow = null;
                    Strings.ChangeCulture(before);
                }
            }, TimeSpan.FromMinutes(3), "the Valve picture test timed out");
        }

        /// <summary>The row of touch sensors meets nothing else in the
        /// picture: not the colorway picker and the buttons beside it, not
        /// the switch between the views, and not the picture's sides. It lay
        /// at the picture's top, in the middle, where the picker stands over
        /// half of it in a window of PadForge's own size. The widths are the
        /// picture's in that window, and in the least one.</summary>
        [Theory]
        [InlineData("steam-controller-2", true, 762, "en")]
        [InlineData("steam-controller-2", false, 762, "en")]
        [InlineData("steam-controller-2", true, 562, "en")]
        [InlineData("steam-controller-2", false, 562, "en")]
        [InlineData("steam-controller-2", true, 762, "ru")]
        [InlineData("steam-controller-2", false, 562, "ru")]
        [InlineData("steam-deck", true, 562, "en")]
        [InlineData("steam-deck", false, 562, "ru")]
        public void TheRowOfTouchSensorsMeetsNothingElse(string profile, bool flat, double width, string language)
        {
            WithPicture(profile, flat, width, language, (page, picture, view) =>
            {
                Rect At(FrameworkElement part) => part.TransformToAncestor(picture).TransformBounds(new Rect(part.RenderSize));
                var sensors = (TouchSensorStrip)page.FindName("TouchSensors");
                var corner = (FrameworkElement)view.FindName("CornerTools");
                Assert.True(((FrameworkElement)view.FindName("AppearancePicker")).IsVisible, "no colorway picker shows, and the test proves nothing");
                Assert.True(sensors.IsVisible, "no row shows, and the test proves nothing");
                Rect row = At(sensors);
                string where = $"{profile} in {picture.ActualWidth} x {picture.ActualHeight}, {language}: the row lies at {row}";
                Assert.True(new Rect(picture.RenderSize).Contains(row), where);
                foreach (var other in new[] { corner, (FrameworkElement)page.FindName("ViewModeToggle") })
                {
                    Assert.True(other.IsVisible && other.ActualWidth > 10, $"{other.Name} does not show");
                    Assert.False(row.IntersectsWith(At(other)), $"{where}, and {other.Name} at {At(other)}");
                }

                // The controller stands over the row with the usual gap.
                double over = ControllerModelFraming.FootRowGap, reach = picture.ActualHeight - row.Top;
                Assert.Equal(new Size(row.Width, reach), sensors.FootRow);
                if (flat)
                {
                    Rect art = At((FrameworkElement)view.FindName("ModelCanvas"));
                    Assert.True(art.Bottom <= row.Top - over + 0.01, $"{where}, and the art ends at {art.Bottom}");
                }
                else
                {
                    var outline = (ControllerModelFraming.Outline)typeof(ControllerModelView)
                        .GetField("_modelOutline", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(view);
                    Assert.NotNull(outline);
                    var (distance, lift) = ControllerModelFraming.Fit(outline, picture.ActualWidth, picture.ActualHeight, reach);
                    var camera = ((HelixToolkit.Wpf.HelixViewport3D)view.FindName("ModelViewPort")).Camera;
                    var at = ((System.Windows.Media.Media3D.PerspectiveCamera)camera).Position;
                    Assert.True((ControllerModelFraming.CameraAt(distance, lift) - at).Length < 1e-3, $"{where}, and the camera stands at {at}");
                }

                // One line where the sensors fit beside each other. Four that
                // do not stand in two, the sticks over the grips.
                var capsules = ((Panel)sensors.Content).Children.Cast<FrameworkElement>().ToList();
                double side = capsules.Sum(c => c.DesiredSize.Width);
                var lines = capsules.GroupBy(c => Math.Round(At(c).Top)).Select(line => line.Count()).ToList();
                Assert.Equal(side <= width - 16 ? new[] { capsules.Count } : new[] { 2, 2 }, lines);
                double middle = (capsules.Min(c => At(c).Left) + capsules.Max(c => At(c).Right)) / 2;
                Assert.True(Math.Abs(width / 2 - middle) <= 1, $"{where}, and its middle at {middle}");
                if (lines.Count == 1)
                    Assert.True(reach + over <= ControllerModelFraming.BottomClear, $"{where}, and one line asks for more room than the picture always keeps");
                else
                    Assert.Equal(("ru", 4), (language, capsules.Count));
            });
        }

        /// <summary>The controls' labels keep clear of the row too: a label
        /// that would lie on it ends over it, and the labels that stand
        /// beside it stay. With the row gone they take the whole
        /// height.</summary>
        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void TheLabelsKeepClearOfTheRowOfTouchSensors(bool flat)
        {
            WithPicture("steam-controller-2", flat, 562, "en", (page, picture, view) =>
            {
                Rect At(FrameworkElement part) => part.TransformToAncestor(picture).TransformBounds(new Rect(part.RenderSize));
                var labels = ((Canvas)view.FindName("AnnotationCanvas")).Children.OfType<Border>().Where(b => b.IsVisible && b.Tag is string).ToList();
                Assert.True(labels.Count > 12, $"{labels.Count} labels show, and the test proves nothing");
                Rect row = At((FrameworkElement)page.FindName("TouchSensors"));
                Assert.All(labels, l => Assert.False(row.IntersectsWith(At(l)), $"the row lies at {row}, and the label {l.Tag} at {At(l)}"));
                Assert.Contains(labels, l => At(l).Left < row.Right && At(l).Right > row.Left);

                // The line that tells a label's inputs stands over the row.
                var show = view.GetType().GetMethod("ShowAnnotationDetail", BindingFlags.Instance | BindingFlags.NonPublic)!;
                show.Invoke(view, new object[] { ((PadViewModel)page.DataContext).Mappings.First(m => m.TargetSettingName == (string)labels[0].Tag) });
                view.UpdateLayout();
                var detail = (Border)view.GetType().GetField("_annotationDetailStrip", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(view);
                Assert.True(detail.IsVisible && detail.ActualHeight > 10);
                Assert.True(At(detail).Bottom < row.Top, $"the row lies at {row}, and the line at {At(detail)}");
            }, height: 1100, labels: true);
        }

        /// <summary>A slot with no touch sensors gives the foot back.</summary>
        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void WithoutTouchSensorsThePictureHasItsWholeFoot(bool flat)
        {
            WithPicture("steam-controller-2", flat, 762, "ru", (page, picture, view) =>
            {
                var sensors = (TouchSensorStrip)page.FindName("TouchSensors");
                var foot = view.GetType().GetProperty("FootRow", BindingFlags.Instance | BindingFlags.NonPublic)!;
                Assert.True(((Size)foot.GetValue(view)!).Height > ControllerModelFraming.BottomClear);
                typeof(TouchSensorStrip).GetMethod("Attach", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(sensors, new object[] { null });
                Assert.Equal(default(Size), (Size)foot.GetValue(view)!);
                picture.UpdateLayout();
                if (flat)
                    Assert.Equal(ControllerModelFraming.PictureRoom(picture.ActualWidth, picture.ActualHeight),
                        ((FrameworkElement)view.FindName("ModelBox")).Margin);
            });
        }

        /// <summary>The room around the art is set when the view is
        /// measured, from the size it is measured at, and arranging it at
        /// that size changes nothing. Set in the arrange alone, the measure
        /// ran with the last arrange's room, and the arrange then took the
        /// art's measure back and laid the view out a second time.</summary>
        [Fact]
        public void TheRoomAroundTheArtIsSetWhenTheViewIsMeasured()
        {
            PageRenderDumpPages.WithApp((app, dispatcher) =>
            {
                var pad = new ControllerModel2DView();
                typeof(ControllerModel2DView).GetMethod("BuildCanvas", BindingFlags.NonPublic | BindingFlags.Instance)!
                    .Invoke(pad, new object[] { "DS4", null });
                var hands = new VRPreviewView();
                typeof(VRPreviewView).GetMethod("Build", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(hands, null);
                foreach (var (view, box) in new[] { ((FrameworkElement)pad, "ModelBox"), (hands, "VrBox") })
                {
                    var art = (FrameworkElement)view.FindName(box);
                    foreach (var (w, h) in s_views)
                    {
                        view.Measure(new Size(w, h));
                        Assert.Equal(ControllerModelFraming.PictureRoom(w, h), art.Margin);
                        view.Arrange(new Rect(0, 0, w, h));
                        Assert.True(art.IsMeasureValid, $"{box} in {w} x {h}: arranging the view took its measure back");
                    }
                }
            }, TimeSpan.FromMinutes(2), "the picture room measure test timed out");
        }
    }
}
