using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using PadForge.Engine;
using PadForge.Engine.RemotePlay.Link;
using PadForge.Engine.Sound;
using PadForge.Services;
using PadForge.Services.RemotePlay.Watch;
using PadForge.ViewModels;
using PadForge.Views;
using Wpf.Ui.Appearance;
using Xunit;
using EmberTheme = PadForge.Common.EmberTheme;
using TextDirection = PadForge.Common.TextDirection;
using ThemeManager = PadForge.Common.Themes.ThemeManager;

namespace PadForge.Tests
{
    /// <summary>Draws the Profiles, Settings and About pages and the Get
    /// Profiles window to pictures without a screen (#574), as
    /// PageRenderDump draws the controller's page: under the app's own
    /// resources and theme, at the page's size in its board's frame, in
    /// states a real setup may not have.
    /// Each test does nothing unless PADFORGE_PAGE_RENDER_DIR names a folder,
    /// and then writes one PNG per state into it, at the scale in
    /// PADFORGE_PAGE_RENDER_SCALE (1.5 when unset), the steps it reached into
    /// steps.txt, and lookups.txt: for each state, every binding of a part
    /// that shows which looks up an ancestor or a named element and found
    /// none.</summary>
    [Collection("WpfApplicationSingleton")]
    public class PageRenderDumpPages
    {
        // A page in a board's frame: the frame's width less the open pane and
        // its edge, and its height less the title bar.
        private const double PaneAndEdge = 249, TitleBar = 48;

        /// <summary>The Profiles board's page (the world-class pass): Default
        /// active beside Forza Wheel and the drop tile, the four starter
        /// profiles, switching on with the game in front, and one shortcut,
        /// Next Profile, on two recorded buttons. Its widths are a page's
        /// beside the sidebar of 264: the board's 1440 frame, then 1280,
        /// the window's own 1100 and its least, 900.</summary>
        [Fact]
        public void DrawProfiles()
        {
            Run("profiles", drawing =>
            {
                const double Board = 1440 - 264, Wide = 1280 - 264, Usual = 1100 - 264, Least = 900 - 264;
                double height = 900 - 52;
                var vm = new SettingsViewModel();
                ProfileListItem Profile(string id, string name, string game, params VirtualControllerType[] slots)
                {
                    var item = new ProfileListItem
                    {
                        Id = id, Name = name,
                        Executables = game == null ? null : Path.GetFileName(game),
                        ExecutablePaths = game,
                    };
                    item.SetTopology(slots.Select(_ => true).ToArray(), slots.Select(t => (int)t).ToArray(),
                        slots.Select(PresetOf).ToArray(), slots.Select(_ => string.Empty).ToArray());
                    Pictures(item);
                    return item;
                }
                // The preset a controller of a type is drawn as.
                static string PresetOf(VirtualControllerType type) => type switch
                {
                    VirtualControllerType.Xbox => "xbox-series-xs-bluetooth",
                    VirtualControllerType.PlayStation => "dualsense-composite",
                    VirtualControllerType.Nintendo => "switch-pro",
                    _ => string.Empty,
                };
                // What the app's service does for the cards while the page shows: each
                // controller's picture, a still of its 3D model.
                static void Pictures(ProfileListItem item)
                {
                    foreach (var controller in item.Controllers)
                    {
                        var (family, finish) = PadForge.Common.StagePictures.StillFor(controller.PresetId, controller.Type, controller.FinishOf);
                        if (family == null)
                        {
                            controller.SetPicture(null, coming: false);
                            continue;
                        }
                        PadForge.Common.StagePictures.MakeStill(family, finish);
                        PadForge.Common.StagePictures.TryGetStill(family, finish, out var color, out _);
                        controller.SetPicture(color, coming: false);
                    }
                }
                var standard = Profile(ProfileListItem.DefaultProfileId, "Default", null,
                    VirtualControllerType.Xbox, VirtualControllerType.PlayStation, VirtualControllerType.Nintendo);
                var rocket = Profile("forza-wheel", "Forza Wheel", @"C:\Games\ForzaHorizon5\ForzaHorizon5.exe",
                    VirtualControllerType.Xbox, VirtualControllerType.Extended);
                var desktop = Profile("desktop", "Desktop", null, VirtualControllerType.KeyboardMouse);
                var wasd = Profile("wasd", "WASD and Mouse", null, VirtualControllerType.KeyboardMouse);
                foreach (var item in new[] { standard, rocket }) vm.ProfileItems.Add(item);
                // Which profile is active is the app's to say, from a static
                // the dump leaves alone, so the board's is set here.
                foreach (var item in vm.ProfileItems) item.IsActive = item == standard;
                vm.EnableAutoProfileSwitching = true;
                vm.ForegroundExeName = "ForzaHorizon5.exe";
                vm.ForegroundProfileName = "Forza Wheel";
                vm.IsForegroundMatched = true;
                var next = new ProfileShortcutViewModel(new GlobalMacroData
                {
                    SwitchMode = SwitchProfileMode.Next,
                    TriggerEntries = new[] { new TriggerButtonEntry { ButtonIndex = 10 }, new TriggerButtonEntry { ButtonIndex = 5 } },
                }, null, null);
                vm.ProfileShortcuts.Add(next);

                var page = new ProfilesPage { DataContext = vm };
                // The External Control card reads the Extras view model,
                // which the window hands the page.
                var extras = new DashboardViewModel();
                page.BindAutomationState(extras);
                var ground = drawing.Ground(page);
                drawing.Step("the page is made");

                // The board's frame, then the narrower windows, each tall
                // enough for the whole page.
                drawing.Picture(ground, "profiles.png", Board, height);
                drawing.Picture(ground, "profiles-1280.png", Wide, 1000);
                drawing.Picture(ground, "profiles-1100.png", Usual, 1250);
                drawing.Picture(ground, "profiles-900.png", Least, 1500);
                double width = Board;

                // Four profiles: the cards and the drop tile start a second line.
                drawing.Picture(ground, "profiles-four.png", width, 1050, () =>
                {
                    vm.ProfileItems.Add(desktop);
                    vm.ProfileItems.Add(wasd);
                });
                vm.ProfileItems.Remove(desktop);
                vm.ProfileItems.Remove(wasd);

                // Each other wording of the In front now line.
                drawing.Picture(ground, "profiles-in-front-none.png", width, height, () =>
                {
                    vm.IsForegroundMatched = false;
                    vm.ForegroundProfileName = null;
                    vm.ForegroundExeName = "explorer.exe";
                });
                drawing.Picture(ground, "profiles-in-front-no-games.png", width, height, () =>
                {
                    rocket.Executables = null;
                    rocket.ExecutablePaths = null;
                });
                rocket.ExecutablePaths = @"C:\Games\ForzaHorizon5\ForzaHorizon5.exe";
                rocket.Executables = "ForzaHorizon5.exe";
                drawing.Picture(ground, "profiles-switching-off.png", width, height, () => vm.EnableAutoProfileSwitching = false);
                vm.EnableAutoProfileSwitching = true;

                // Another profile active, and a profile with no controllers.
                drawing.Picture(ground, "profiles-another-active.png", width, height, () =>
                {
                    standard.IsActive = false;
                    rocket.IsActive = true;
                });
                rocket.IsActive = false;
                standard.IsActive = true;
                drawing.Picture(ground, "profiles-no-controllers.png", width, height, () => rocket.SetTopology(null, null));
                // More controllers than the card has room for at full size: five share the
                // row, narrower. Then more than fit at the least size: some, and the count
                // of the rest.
                var five = new[] { VirtualControllerType.Xbox, VirtualControllerType.PlayStation, VirtualControllerType.Nintendo,
                    VirtualControllerType.KeyboardMouse, VirtualControllerType.Xbox };
                drawing.Picture(ground, "profiles-three-controllers.png", width, height, () =>
                {
                    rocket.SetTopology(five.Take(3).Select(_ => true).ToArray(), five.Take(3).Select(type => (int)type).ToArray(),
                        five.Take(3).Select(PresetOf).ToArray(), null);
                    Pictures(rocket);
                });
                drawing.Picture(ground, "profiles-five-controllers.png", width, height, () =>
                {
                    rocket.SetTopology(five.Select(_ => true).ToArray(), five.Select(type => (int)type).ToArray(),
                        five.Select(PresetOf).ToArray(), null);
                    Pictures(rocket);
                });
                drawing.Picture(ground, "profiles-five-controllers-900.png", Least, 1500);
                rocket.SetTopology(new[] { true, true }, new[] { (int)VirtualControllerType.Xbox, (int)VirtualControllerType.Extended },
                    new[] { PresetOf(VirtualControllerType.Xbox), string.Empty }, null);
                Pictures(rocket);

                // The shortcut while it records, and on Specific Profile with
                // the profile picker after its action.
                var held = next.Data.TriggerEntries;
                drawing.Picture(ground, "profiles-shortcut-recording.png", width, height, () =>
                {
                    next.Data.TriggerEntries = null;
                    next.IsRecording = true;
                    next.RecordingCountdown = 4;
                });
                next.Data.TriggerEntries = held;
                next.CancelRecording();
                drawing.Picture(ground, "profiles-shortcut-specific.png", width, height, () => next.SwitchMode = SwitchProfileMode.Specific);
                drawing.Picture(ground, "profiles-shortcut-specific-900.png", Least, 1500);
                next.SwitchMode = SwitchProfileMode.Next;
                // No buttons recorded, and no shortcut at all.
                drawing.Picture(ground, "profiles-shortcut-none.png", width, height, () =>
                {
                    next.Data.TriggerEntries = null;
                    next.NotifyComboChanged();
                });
                next.Data.TriggerEntries = held;
                next.NotifyComboChanged();
                drawing.Picture(ground, "profiles-no-shortcuts.png", width, height, () => vm.ProfileShortcuts.Clear());
                vm.ProfileShortcuts.Add(next);

                // External Control with Automation on: at its lowest level,
                // and at Send Inputs, whose line is the longest.
                drawing.Picture(ground, "profiles-external-control-on.png", width, height, () => extras.EnableAutomation = true);
                drawing.Picture(ground, "profiles-external-control-send-inputs.png", width, height,
                    () => extras.AutomationLevel = PadForge.Services.Automation.AutomationLevel.SendInputs);
                drawing.Picture(ground, "profiles-external-control-send-inputs-900.png", Least, 1500);
                extras.AutomationLevel = PadForge.Services.Automation.AutomationLevel.Commands;
                extras.EnableAutomation = false;
            });
        }

        /// <summary>The Plugins page's cards (#597): off, on with no plugin,
        /// on with the Test Controller and Replay on, a recording open and
        /// four plugins in four states, its More open on a plugin's log, at
        /// the window's own width too, and Game Mods beside it at the same
        /// width. The processes are the test's own stand-ins.</summary>
        [Fact]
        public void DrawPlugins()
        {
            Run("plugins", drawing =>
            {
                const double Board = 1440 - 264, Usual = 1100 - 264;
                var s = PadForge.Resources.Strings.Strings.Instance;
                string dir = Path.Combine(Path.GetTempPath(), "PadForge.Tests.DrawPlugins." + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(dir);
                using var host = new PadForge.Services.Automation.AutomationHost(new RecordingAutomationTarget(), new InlineAutomationUi(),
                    "PadForge.Tests.Draw." + Guid.NewGuid().ToString("N"), _ => PadForge.Services.Automation.AutomationProgram.Unknown,
                    automationPipeName: "PadForge.Tests.Draw.Automation." + Guid.NewGuid().ToString("N"));
                var launcher = new PluginManagerTests.FakeLauncher();
                long now = 1_000_000;
                var manager = new PadForge.Services.Plugins.PluginManager(launcher, "pipe", () => now,
                    commandFor: p => new PadForge.Services.Plugins.PluginCommand(p, p, dir), timer: false,
                    // The open and the hash run on this thread, so each start is
                    // made before the next line reads the launcher.
                    runCheck: work => work());
                var dash = new DashboardViewModel
                {
                    RemoteLink = new SettingsViewModel(),
                    DiscoverOpenXrRuntimes = () => Array.Empty<PadForge.Engine.Common.OpenXr.OpenXrRuntimeEntry>(),
                };
                dash.HeadTrackingFreeTrack = false;
                dash.HeadTrackingOpenXr = false;
                using var plugins = new PadForge.Services.Plugins.PluginsController(host, dash, drawing.App.Dispatcher, manager);
                var page = new ExtrasPage { DataContext = dash };
                var ground = drawing.Ground(page);
                drawing.Step("the Extras page is made");
                try
                {
                    drawing.Picture(ground, "plugins-off.png", Board, 1100, () => page.Show("Plugins"));
                    dash.EnablePlugins = true;
                    drawing.Picture(ground, "plugins-empty.png", Board, 1100);

                    string File(string name)
                    {
                        string path = Path.Combine(dir, name);
                        System.IO.File.WriteAllText(path, name);
                        return path;
                    }
                    // The board's plugins: Pedal Box runs, declared its
                    // settings and is signed, Wheel Bridge failed five times,
                    // Lap Timer started and never connected, leds.ps1
                    // changed since it was approved (#600 items 17 and 18,
                    // N9).
                    foreach (var name in new[] { "pedals.exe", "WheelBridge.exe", "LapTimer.exe", "leds.ps1" })
                        dash.PluginActions.Add(dash.PluginActions.Describe(File(name)));
                    var runs = manager.Snapshot();
                    runs[0].Signer = "Example Studio";
                    runs[0].SignerKey = "ABABABABABABABABABABABABABABABABABABABABABABABABABABABABABABABAB";
                    runs[2].Name = "Lap Timer";
                    manager.SetEngine(true);
                    var pedals = manager.AcceptToken(launcher.Starts[0].Variables[PadForge.Services.Plugins.PluginManager.TokenVariable], launcher.Starts[0].Process.Id);
                    pedals.Named("Pedal Box");
                    pedals.Log("Found the board on COM4.");
                    var set = runs[0].Settings;
                    string Declare(string line) => PadForge.Services.Plugins.PluginLines.Answer(set, PadForge.Services.Automation.AutomationLine.Parse(line));
                    Declare("setting key=curve kind=choice name=\"Brake Curve\" {\"choices\":[\"Linear\",\"Progressive\"],\"default\":\"Linear\"}");
                    set.Set(null, "curve", "Progressive");
                    Declare("setting key=dead kind=number name=\"Dead Zone\" min=0 max=20 unit=% default=3");
                    Declare("setting key=port kind=status name=Port");
                    Declare("setting key=port value=COM4");
                    Declare("setting key=cal kind=button name=Calibrate help=\"Press each pedal fully once.\"");
                    Declare("setting key=steer kind=pad name=\"Steer by Hand\" stay=1");
                    set.Set(null, "steer", "24,40");
                    Declare("setting key=about kind=help device=pedals help=\"Three pedals on one USB serial board. Calibrate from Pedal Box’s settings after a firmware update.\"");
                    Declare("setting key=clutch kind=switch name=\"Clutch Inverted\" device=pedals");
                    set.Set("pedals", "clutch", "true");
                    // Wheel Bridge exits again and again until it stops.
                    for (int i = 0; i < 5; i++)
                    {
                        launcher.Starts.Last(st => st.Command.Program == runs[1].Path).Process.Exit(1);
                        now += runs[1].PauseMs;
                        manager.Tick();
                    }
                    // Lap Timer never says hello: ended at each deadline and
                    // started again after a growing pause.
                    for (int i = 0; i < 3; i++)
                    {
                        if (i > 0)
                        {
                            now += runs[2].PauseMs;
                            manager.Tick();
                        }
                        now += PadForge.Services.Plugins.PluginManager.HelloDeadlineMs;
                        manager.CheckHello();
                    }
                    // leds.ps1 changed since it was approved.
                    manager.SetEnabled(runs[3], false);
                    System.IO.File.WriteAllText(runs[3].Path, "edited");
                    manager.SetEnabled(runs[3], true);

                    dash.TestControllerOn = true;
                    plugins.BuiltIns.TestSettings.Set(null, PadForge.Services.Plugins.TestControllerPattern.KeyHand, "true");
                    plugins.BuiltIns.TestSettings.Set(null, PadForge.Services.Plugins.TestControllerPattern.KeyLeftStick, "38,-40");
                    plugins.BuiltIns.TestSettings.Set(null, PadForge.Services.Plugins.TestControllerPattern.KeyRightTrigger, "70");
                    plugins.BuiltIns.TestSettings.Set(null, "hand-a", "true");
                    plugins.BuiltIns.TestSettings.PluginSet(null, PadForge.Services.Plugins.TestControllerPattern.KeyRate, "1,000");
                    plugins.Refresh();
                    drawing.Picture(ground, "plugins-closed.png", Board, 1300);

                    // Open: the Test Controller's card and Pedal Box's, as the
                    // board draws them.
                    void Open(bool open)
                    {
                        foreach (var card in Descendants<PadForge.Controls.FoldCard>(page))
                        {
                            string id = System.Windows.Automation.AutomationProperties.GetAutomationId(card);
                            if (id == "Plugins_TestControllerCard" || id == "Plugins_Card_" + dash.PluginRows[0].Number) card.IsExpanded = open;
                        }
                    }
                    drawing.Picture(ground, "plugins-on.png", Board, 2400, () =>
                    {
                        Open(true);
                        plugins.BuiltIns.TestSettings.PluginSet(null, PadForge.Services.Plugins.TestControllerPattern.KeyRate, "1,000");
                    });
                    drawing.Picture(ground, "plugins-1100.png", Usual, 2700);
                    Open(false);

                    var more = (Expander)page.FindName("PluginsMore");
                    more.IsExpanded = true;
                    dash.SelectedLogPlugin = dash.PluginRows[0];
                    drawing.Picture(ground, "plugins-more.png", Board, 1500);
                    more.IsExpanded = false;

                    // A plugin device's own card on the device panel.
                    var deviceHost = new PluginSettingsHost(set, "pedals", "Device_Plugin_pedals", drawing.App.Dispatcher);
                    var deviceCard = new Border { Width = 520, Padding = new Thickness(20, 14, 12, 10) };
                    deviceCard.SetResourceReference(FrameworkElement.StyleProperty, "CardBorder");
                    var deviceStack = new StackPanel();
                    deviceStack.Children.Add(new TextBlock { Text = string.Format(s.Plugins_Device_Settings_Format, "Pedal Box"), FontSize = 15, FontWeight = FontWeights.SemiBold });
                    deviceStack.Children.Add(new PluginSettingsView { DataContext = deviceHost, LabelWidth = 170, CompactMargin = new Thickness(0) });
                    deviceCard.Child = deviceStack;
                    deviceCard.Margin = new Thickness(24);
                    deviceCard.VerticalAlignment = VerticalAlignment.Top;
                    drawing.Picture(drawing.Ground(deviceCard), "plugin-device-card.png", 568, 300);

                    dash.EnableGameModServer = true;
                    dash.IsGameModServerRunning = true;
                    dash.GameModServerStatus = string.Format(s.Server_ListeningOn_Format, 6969);
                    drawing.Picture(ground, "compare-gamemods.png", Board, 700, () => page.Show("GameMods"));
                }
                finally
                {
                    dash.EnablePlugins = false;
                    try { Directory.Delete(dir, true); } catch (IOException) { }
                }
            });
        }

        /// <summary>An icon in a program's place: a square of a color of the
        /// program's own key, so the rows' icons differ as programs' do.</summary>
        private static ImageSource StandInIcon(string program)
        {
            int hash = 0;
            foreach (char c in program ?? string.Empty) hash = hash * 31 + c;
            var color = Color.FromRgb((byte)(80 + (hash & 0x7F)), (byte)(80 + ((hash >> 7) & 0x7F)), (byte)(80 + ((hash >> 14) & 0x7F)));
            var drawing = new GeometryDrawing(new SolidColorBrush(color), null, new RectangleGeometry(new Rect(0, 0, 24, 24), 5, 5));
            var image = new DrawingImage(drawing);
            image.Freeze();
            return image;
        }

        /// <summary>A consent store with a fixed list, for the Allowed
        /// Programs card.</summary>
        private sealed class DrawnConsent : IAutomationConsent
        {
            public readonly List<AllowedProgramView> List = new();
            public IReadOnlyList<AllowedProgramView> Allowed => List;
            public event EventHandler Changed { add { } remove { } }
            public void Remove(string key) { }
            public void AllowAssistant(string hostKey, string hostName, string program) { }
            public void ForgetAssistant(string hostKey, string program) { }
        }

        /// <summary>Pictures what the flyout shows, out of its window and in
        /// its place at the end of its slide.</summary>
        private static void FlyoutLine(Drawing drawing, string file, Action<ProfileSwitchOverlay> show)
        {
            var flyout = new ProfileSwitchOverlay();
            show(flyout);
            flyout.Left = -32000;
            flyout.Top = -32000;
            flyout.StopTimers();
            flyout.FlyoutPanel.RenderTransform = null;
            var content = (FrameworkElement)flyout.Content;
            flyout.Content = null;
            flyout.Close();
            drawing.PictureControl(content, file);
        }

        /// <summary>The whole title bar, read from the main window's own
        /// markup without its handlers, in a window of its own.</summary>
        private static Window TitleBarWindow(double width, Action<FrameworkElement> show)
        {
            string window = ExtrasPageTests.RepoText("PadForge.App", "MainWindow.xaml");
            int from = window.IndexOf("<ui:TitleBar x:Name=\"AppTitleBar\"", StringComparison.Ordinal);
            int to = window.IndexOf("</ui:TitleBar>", from, StringComparison.Ordinal) + "</ui:TitleBar>".Length;
            string markup = System.Text.RegularExpressions.Regex.Replace(window.Substring(from, to - from),
                "\\s(Click|CloseClicked|MaximizeClicked|MouseLeftButtonDown)=\"\\w+\"", string.Empty)
                .Replace("Source=\"/Resources/", "Source=\"pack://application:,,,/PadForge;component/Resources/");
            string head = window.Substring(0, window.IndexOf('>'));
            var spaces = System.Text.RegularExpressions.Regex.Matches(head, "xmlns(:\\w+)?=\"[^\"]+\"")
                .Select(m => m.Value.Contains("clr-namespace") ? m.Value.Insert(m.Value.Length - 1, ";assembly=PadForge") : m.Value);
            var bar = (FrameworkElement)System.Windows.Markup.XamlReader.Parse(
                markup.Replace("<ui:TitleBar x:Name=\"AppTitleBar\"", "<ui:TitleBar " + string.Join(" ", spaces) + " x:Name=\"AppTitleBar\""));
            show(bar);
            return new Wpf.Ui.Controls.FluentWindow { ExtendsContentIntoTitleBar = true, Width = width, Height = 100, Content = new Border { Child = bar, VerticalAlignment = VerticalAlignment.Top } };
        }

        /// <summary>The title bar's connected mark, read from the main
        /// window's own markup, so the picture is of what the window
        /// draws.</summary>
        private static Button ConnectedMarkFromWindow()
        {
            string window = ExtrasPageTests.RepoText("PadForge.App", "MainWindow.xaml");
            int from = window.IndexOf("<Button x:Name=\"ConnectedMark\"", StringComparison.Ordinal);
            int to = window.IndexOf("</Button>", from, StringComparison.Ordinal) + "</Button>".Length;
            string markup = window.Substring(from, to - from)
                .Replace(" Click=\"ConnectedMark_Click\"", string.Empty)
                .Replace("<Button x:Name=\"ConnectedMark\"", "<Button xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\" "
                    + "xmlns:x=\"http://schemas.microsoft.com/winfx/2006/xaml\" xmlns:common=\"clr-namespace:PadForge.Common;assembly=PadForge\" xmlns:controls=\"clr-namespace:PadForge.Controls;assembly=PadForge\"");
            return (Button)System.Windows.Markup.XamlReader.Parse(markup);
        }

        /// <summary>The Touch Controller's page (#599) on a store of the
        /// test's own: off with no pad, then on with three pads drawn by the
        /// overlay's renderer, the second chosen, each status line the
        /// service gives, at the board's width and the window's own, and the
        /// owner's window size. Then the catalog's On Screen group with the
        /// new tile, and Home with the extra on.</summary>
        [Fact]
        public void DrawTouchController()
        {
            Run("touchcontroller", drawing =>
            {
                const double Board = 1440 - 264, Usual = 1100 - 264, Owner = 1721 - 264;
                var dash = new DashboardViewModel
                {
                    RemoteLink = new SettingsViewModel(),
                    DiscoverOpenXrRuntimes = () => Array.Empty<PadForge.Engine.Common.OpenXr.OpenXrRuntimeEntry>(),
                };
                dash.HeadTrackingFreeTrack = false;
                dash.HeadTrackingOpenXr = false;
                var store = new DrawnPadStore();
                var touch = dash.TouchControllerPage;
                touch.Store = store;
                var status = new DrawnTouchStatus();
                touch.Attach(status);
                var page = new ExtrasPage { DataContext = dash };
                var ground = drawing.Ground(page);
                drawing.Step("the Extras page is made");
                drawing.Picture(ground, "touch-empty.png", Board, 1900, () => page.Show("TouchController"));

                string racing = store.Add(PadForge.Common.TouchController.TouchControllerStarter.Racing, "Racing");
                store.Add(PadForge.Common.TouchController.TouchControllerStarter.FullGamepad, "Full Gamepad");
                store.Add(PadForge.Common.TouchController.TouchControllerStarter.Handheld, "Handheld");
                dash.EnableTouchController = true;
                dash.TouchControllerPadId = racing;
                status.Set(new PadForge.Services.TouchController.TouchControllerStatus(true, racing, "Racing",
                    PadForge.Services.TouchController.TouchControllerAbsence.None, false, false,
                    PadForge.Services.TouchController.TouchControllerService.DisplayOf("")));
                touch.Rebuild();
                drawing.Step("rows: " + string.Join(", ", touch.Pads.Select(r => r.Name + (r.Picture == null ? " (no picture)" : " " + r.Picture.PixelWidth + "x" + r.Picture.PixelHeight) + (r.IsChosen ? " (shown)" : ""))));
                drawing.Step("pad shown: " + string.Join(", ", touch.PadChoices.Select(c => c.Label)) + "; chosen " + touch.PadShown);
                Assert.Equal(racing, touch.PadShown);
                Assert.Equal(4, touch.PadChoices.Count);
                drawing.Picture(ground, "touch-on.png", Board, 2100, () => page.Show("TouchController"));
                drawing.Picture(ground, "touch-on-usual.png", Usual, 2300);
                drawing.Picture(ground, "touch-on-least.png", 900 - 264, 2600);
                drawing.Picture(ground, "touch-on-owner.png", Owner, 1040 - 52);

                foreach (var (file, absence, hidden) in new[]
                {
                    ("touch-status-hidden.png", PadForge.Services.TouchController.TouchControllerAbsence.None, true),
                    ("touch-status-exclusive.png", PadForge.Services.TouchController.TouchControllerAbsence.ExclusiveFullScreen, false),
                    ("touch-status-nopad.png", PadForge.Services.TouchController.TouchControllerAbsence.NoPadChosen, false),
                })
                {
                    status.Set(new PadForge.Services.TouchController.TouchControllerStatus(true, racing, "Racing", absence, hidden, false,
                        PadForge.Services.TouchController.TouchControllerService.DisplayOf("")));
                    drawing.Picture(ground, file, Board, 420);
                }
                drawing.Picture(ground, "touch-catalog.png", Board, 1300, () => page.Show(null));
                var home = new HomePage { DataContext = dash };
                drawing.Picture(drawing.Ground(home), "touch-home.png", Board, 1400);
                touch.PageShown = false;
                touch.Attach(null);
            });
        }

        private sealed class DrawnPadStore : ITouchControllerPadStore
        {
            private readonly List<PadForge.Common.TouchController.TouchControllerPad> _pads = new();
            public List<PadForge.Common.TouchController.TouchControllerPad> Ordered()
            {
                var list = _pads.Select(p => p.Clone()).ToList();
                list.Sort(PadForge.Common.TouchController.TouchControllerPads.Compare);
                return list;
            }
            public PadForge.Common.TouchController.TouchControllerPad Find(string id) => _pads.FirstOrDefault(p => p.Id == id)?.Clone();
            public string Save(PadForge.Common.TouchController.TouchControllerPad pad)
            {
                var kept = pad.Clone();
                kept.Id ??= "d" + _pads.Count;
                _pads.RemoveAll(p => p.Id == kept.Id);
                _pads.Add(kept);
                pad.Id = kept.Id;
                return kept.Id;
            }
            public bool Delete(string id) => _pads.RemoveAll(p => p.Id == id) > 0;
            public event Action Changed { add { } remove { } }
            public event Action Reloaded { add { } remove { } }
            public string Add(PadForge.Common.TouchController.TouchControllerStarter starter, string name)
                => Save(PadForge.Common.TouchController.TouchControllerStarters.Make(starter, name));
        }

        private sealed class DrawnTouchStatus : ITouchControllerPageActions
        {
            public PadForge.Services.TouchController.TouchControllerStatus Status { get; private set; }
                = new(false, "", null, PadForge.Services.TouchController.TouchControllerAbsence.Off, false, false,
                    PadForge.Services.TouchController.TouchControllerService.DisplayOf(""));
            public event EventHandler StatusChanged;
            public void Set(PadForge.Services.TouchController.TouchControllerStatus status)
            {
                Status = status;
                StatusChanged?.Invoke(this, EventArgs.Empty);
            }
            public void ArrangePad(string padId) { }
            public void ArrangeNewPad(PadForge.Common.TouchController.TouchControllerStarter starter) { }
            public void CancelArrange() { }
            public IReadOnlyList<string> MappingLabels(PadForge.Common.TouchController.TouchControllerPad pad) => new string[pad.Controls.Count];
        }

        /// <summary>The Automation and Plugins extras (#597): the catalog with
        /// its fourth group, the Automation page off, then on with programs
        /// connected, two questions waiting, a record of calls and every
        /// part a later build provides, its More open, at the window's own
        /// width too, the Plugins page off and on, and beside them the Game
        /// Mods and Overlays pages at the same width to hold them against.
        /// Then Home with both extras on, and the request card.</summary>
        [Fact]
        public void DrawAutomation()
        {
            Run("automation", drawing =>
            {
                const double Board = 1440 - 264, Usual = 1100 - 264;
                var s = PadForge.Resources.Strings.Strings.Instance;
                var now = new DateTimeOffset(2026, 11, 23, 16, 4, 0, TimeSpan.Zero);
                using var host = new PadForge.Services.Automation.AutomationHost(new RecordingAutomationTarget(), new InlineAutomationUi(),
                    "PadForge.Tests.Draw." + Guid.NewGuid().ToString("N"), _ => PadForge.Services.Automation.AutomationProgram.Unknown, () => now);
                var dash = new DashboardViewModel
                {
                    RemoteLink = new SettingsViewModel(),
                    DiscoverOpenXrRuntimes = () => Array.Empty<PadForge.Engine.Common.OpenXr.OpenXrRuntimeEntry>(),
                    AutomationExePath = @"C:\PadForge\PadForge.exe",
                };
                dash.HeadTrackingFreeTrack = false;
                dash.HeadTrackingOpenXr = false;
                dash.AttachAutomation(host, drawing.App.Dispatcher);
                // The assistant programs found, as the check run
                // reports them, each with an icon of its own colors in place
                // of a program's on the bench (#600 item 9).
                var checks = new List<PadForge.Services.Install.UserInstall.AssistantCheck>();
                void Found(string key, string entry, string skill)
                {
                    checks.RemoveAll(c => c.Key == key);
                    checks.Add(new PadForge.Services.Install.UserInstall.AssistantCheck(key, @"C:\Programs\" + key + ".exe", entry, skill, null));
                }
                dash.AssistantInstallSeam = request => System.Threading.Tasks.Task.FromResult(new PadForge.Services.Install.InstallRun(0, null,
                    System.Text.Json.JsonSerializer.Serialize(checks.Select(c => new { key = c.Key, program = c.Program, entry = c.Entry, skill = c.Skill, settings = c.Settings }))));
                dash.AssistantIconSeam = program => StandInIcon(program);
                dash.AssistantFindSeam = key => checks.FirstOrDefault(c => c.Key == key)?.Program;
                Found("claude-code", "missing", "missing");
                Found("vscode", "missing", "missing");
                var page = new ExtrasPage { DataContext = dash };
                var ground = drawing.Ground(page);
                drawing.Step("the Extras page is made");
                // The Scripts card's rows as the board draws them (#600 item 26).
                var scripts = page.ScriptsCardModel;
                scripts.RunSeam = request => System.Threading.Tasks.Task.FromResult(request.What switch
                {
                    PadForge.Services.Install.InstallWhat.AutoHotkey => new PadForge.Services.Install.InstallRun(0, null, "current"),
                    PadForge.Services.Install.InstallWhat.Python => new PadForge.Services.Install.InstallRun(6, null,
                        "older\nplace older " + @"C:\Users\you\AppData\Roaming\Python\Python314\site-packages\padforge.py"),
                    _ => new PadForge.Services.Install.InstallRun(7, null, "not installed"),
                });
                scripts.RefreshAsync().Wait();

                dash.EngineStateKey = "Running";
                drawing.Picture(ground, "automation-catalog.png", Board, 1180, () => page.Show(null));
                dash.AutomationStatus = s.Automation_Status_Off;
                drawing.Picture(ground, "automation-off.png", Board, 1100, () => page.Show("Automation"));
                Found("claude-code", "current", "current");
                dash.EnableAutomation = true;
                dash.IsAutomationRunning = true;
                dash.AutomationLevel = PadForge.Services.Automation.AutomationLevel.Read;
                dash.AutomationStatus = s.Automation_Status_NoPrograms;
                dash.PressAssistantAsync(dash.AssistantRows.Single(r => r.Key == "claude-code"), AssistantRowButton.Add).Wait();
                drawing.Picture(ground, "automation-on-idle.png", Board, 1100, () => page.Show("Automation"));
                // The More of the Assistants card open, with Copy Settings
                // and Copy a Message, after a copy.
                var more = (Expander)page.FindName("AutomationMore");
                dash.AutomationClipboardSeam = _ => { };
                dash.CopyAutomationMessageCommand.Execute(null);
                drawing.Picture(ground, "automation-more.png", Board, 1250, () => more.IsExpanded = true);
                more.IsExpanded = false;
                // Answer From Another Device under the More, with a device
                // paired, and its pairing window (#600, board Assistants-Web).
                var answers = new PadForge.Services.WebAnswer(() => now) { RowShows = () => true };
                answers.Load(new[]
                {
                    new PadForge.Services.AnswerDeviceData
                    {
                        Id = "d1", Name = "Pixel 8", KeyHash = new string('a', 64),
                        Paired = now.AddMinutes(-24).UtcDateTime, LastAnswered = now.AddMinutes(-3).UtcDateTime,
                    },
                });
                dash.AnswerAccess = new AnswerAccessViewModel(answers, () => now);
                drawing.Picture(ground, "automation-more-answer.png", Board, 1400, () => more.IsExpanded = true);
                more.IsExpanded = false;
                answers.SetAddress("https://192.168.1.24:8080", null);
                drawing.PictureWindow(new AnswerPairDialog(answers), "automation-answer-pairing.png");
                dash.AnswerAccess = null;

                // On and busy: two programs connected, a question waiting,
                // the rows in each state, two programs allowed, and a record
                // with a run of identical reads and a change to undo.
                Found("claude-desktop", "current", "upload");
                Found("codex", "current", "older");
                dash.AutomationLevel = PadForge.Services.Automation.AutomationLevel.ChangeSettings;
                var claudeCode = host.Clients.Add("claude-code (claude.exe)", PadForge.Services.Automation.AutomationClientKind.Assistant, 5100, "PadForge.exe");
                var steer = host.Clients.Add("Steer Assist", PadForge.Services.Automation.AutomationClientKind.Script, 5200, "AutoHotkey64.exe");
                var laps = host.Clients.Add("Lap Timer", PadForge.Services.Automation.AutomationClientKind.Script, 5300, "python.exe");
                dash.AutomationStatus = MainWindow.AutomationStatusLine(ExternalControlService.PipeState.Serving, ExternalControlService.PipeState.Serving,
                    host.Clients.Snapshot());
                dash.RefreshAssistantRowsAsync().Wait();
                var consent = new DrawnConsent();
                consent.List.Add(new AllowedProgramView("steer", "Steer Assist", @"AutoHotkey64.exe running C:\Scripts\steer.ahk",
                    PadForge.Services.Automation.AutomationLevel.SendInputs, null, true,
                    new PadForge.Services.Automation.ProgramReach { Devices = new[] { new PadForge.Services.Automation.ReachDevice(Guid.NewGuid(), "Xbox Wireless Controller") } }));
                consent.List.Add(new AllowedProgramView("pedals", "Pedal Curve", @"python.exe running C:\Scripts\pedals.py",
                    PadForge.Services.Automation.AutomationLevel.SendInputs, now.AddDays(-1), false));
                // A script its own ask holds to its own devices while its row
                // keeps all of PadForge (#600 DESIGN-2 N3).
                consent.List.Add(new AllowedProgramView("laps", "Lap Timer", @"python.exe running C:\Scripts\laps.py",
                    PadForge.Services.Automation.AutomationLevel.SendInputs, null, true, null, AsksOwnNow: true));
                dash.AttachConsent(consent);
                PadForge.Services.Automation.AutomationActivityEntry Call(int minute, string program, PadForge.Services.Automation.AutomationAskKind kind,
                    bool ok, string argument = null, int second = 0)
                    => new PadForge.Services.Automation.AutomationActivityEntry(now.AddMinutes(minute - 4).AddSeconds(second),
                        new PadForge.Services.Automation.AutomationProgram(program, 4000 + minute, program + ".exe"),
                        new PadForge.Services.Automation.AutomationAsk(kind, argument), ok ? "ok" : "error not-allowed", ok);
                var undoable = Call(1, "Claude Code", PadForge.Services.Automation.AutomationAskKind.ControllerOff, true, "2") with { Spell = 3 };
                host.Activity.Add(undoable);
                host.Activity.Add(Call(2, "Steer Assist", PadForge.Services.Automation.AutomationAskKind.Own, true, "D1 LeftX"));
                host.Activity.Add(Call(3, "Claude Code", PadForge.Services.Automation.AutomationAskKind.Read, true, "D1", 1));
                host.Activity.Add(Call(3, "Claude Code", PadForge.Services.Automation.AutomationAskKind.Read, true, "D1", 20));
                host.Activity.Add(Call(3, "Claude Code", PadForge.Services.Automation.AutomationAskKind.Read, true, "D1", 41));
                host.Activity.Add(Call(4, "powershell", PadForge.Services.Automation.AutomationAskKind.EngineOff, false));
                // Output a program fed, held from a window with rights (#600).
                host.Activity.Add(new PadForge.Services.Automation.AutomationActivityEntry(now.AddMinutes(1),
                    new PadForge.Services.Automation.AutomationProgram("Steer Assist", 5200, "AutoHotkey64.exe"),
                    new PadForge.Services.Automation.AutomationAsk(PadForge.Services.Automation.AutomationAskKind.Held, "Registry Editor"),
                    "err output-held", false));
                host.CanUndo = e => e.Spell == 3;
                host.Undo = _ => { };
                var telemetry = new PadForge.Services.Automation.AutomationProgram("Telemetry Bridge", 4300, "python.exe", @"C:\Tools\python.exe");
                host.Approvals.AskAsync(new PadForge.Services.Automation.ApprovalRequest(telemetry, "Allow Telemetry Bridge to work with PadForge at Read?",
                    new[] { @"python.exe running C:\Tools\telemetry_bridge.py. It asks once." }));
                drawing.Picture(ground, "automation-busy.png", Board, 2300, () => page.Show("Automation"));
                // The Scripts card's More open (#600 item 26).
                var scriptsMore = (Expander)page.FindName("ScriptsMore");
                drawing.Picture(ground, "automation-scripts-more.png", Board, 2500, () => scriptsMore.IsExpanded = true);
                scriptsMore.IsExpanded = false;
                dash.AutomationActivity[1].IsOpen = true;
                drawing.Picture(ground, "automation-busy-run-open.png", Board, 2400);
                dash.AutomationActivity[1].IsOpen = false;
                drawing.Picture(ground, "automation-1100.png", Usual, 2600);
                foreach (var waiting in dash.AutomationRequests.ToList()) waiting.DenyCommand.Execute(null);
                var playnite = new PadForge.Services.Automation.AutomationProgram("Playnite", 4100, "Playnite.DesktopApp.exe");
                string[] runs = { @"C:\Tools\SimHub\SimHubWPF.exe", "Arguments: --minimized" };
                host.Clients.Remove(claudeCode.Id);
                host.Clients.Remove(steer.Id);
                host.Clients.Remove(laps.Id);

                // The title bar's connected mark, drawn from the window's own
                // markup: programs on this PC, then one from the web.
                foreach (var (file, web) in new[] { ("automation-mark.png", false), ("automation-mark-web.png", true) })
                {
                    var mark = ConnectedMarkFromWindow();
                    var clients = new[]
                    {
                        new PadForge.Services.Automation.AutomationClient(1, "claude-code (claude.exe)", PadForge.Services.Automation.AutomationClientKind.Assistant, 1, "PadForge.exe", now),
                        new PadForge.Services.Automation.AutomationClient(2, web ? "claude.ai" : "Steer Assist", PadForge.Services.Automation.AutomationClientKind.Script, 2, "x.exe", now),
                    };
                    var state = MainWindow.ConnectedMarkState(clients, c => web && c.Id == 2, "Devices", null);
                    mark.Visibility = state.Shows ? Visibility.Visible : Visibility.Collapsed;
                    ((TextBlock)mark.FindName("ConnectedMarkGlyph")).Text = state.Web ? "\uE774" : "\uE839";
                    ((TextBlock)mark.FindName("ConnectedMarkCount")).Text = state.Count.ToString(System.Globalization.CultureInfo.CurrentCulture);
                    drawing.Step(file + ": " + state.Words);
                    drawing.PictureControl(mark, file, 12);
                }

                drawing.Picture(ground, "plugins-off.png", Board, 700, () => page.Show("Plugins"));
                drawing.Picture(ground, "plugins-on.png", Board, 700, () => dash.EnablePlugins = true);
                drawing.Picture(ground, "automation-catalog-on.png", Board, 1180, () => page.Show(null));

                // The pages they are held against, at the same width.
                dash.EnableGameModServer = true;
                dash.IsGameModServerRunning = true;
                dash.GameModServerStatus = string.Format(s.Server_ListeningOn_Format, 6969);
                drawing.Picture(ground, "compare-gamemods.png", Board, 700, () => page.Show("GameMods"));
                dash.OverlaysAnyEnabled = true;
                drawing.Picture(ground, "compare-overlays.png", Board, 700, () => page.Show("Overlays"));
                // A choice of a few, its reset and a line under it, as the
                // level's row has.
                dash.MagnifierEnabled = true;
                drawing.Picture(ground, "compare-magnifier.png", Board, 1000, () => page.Show("Magnifier"));

                // Home with both extras on, beside one controller, which takes
                // Home past its first page.
                dash.OnlineDevices = 1;
                dash.SlotSummaries.Add(new SlotSummary(0)
                {
                    OutputType = VirtualControllerType.KeyboardMouse, PresetName = "Keyboard + Mouse", TypeInstanceLabel = "1", SlotNumber = 1,
                });
                var home = new HomePage { DataContext = dash };
                drawing.Picture(drawing.Ground(home), "automation-home.png", Board, 1400);

                // The request card: two questions, the first with more lines
                // than the card shows, then one alone.
                foreach (var waiting in dash.AutomationRequests.ToList()) waiting.DenyCommand.Execute(null);
                host.Approvals.AskAsync(new PadForge.Services.Automation.ApprovalRequest(
                    new PadForge.Services.Automation.AutomationProgram(null, 4300, "python.exe"),
                    "Send keyboard input to Windows from a macro",
                    Enumerable.Range(1, 8).Select(i => "Macro " + i + " types into the window in front").ToArray()));
                host.Approvals.AskAsync(new PadForge.Services.Automation.ApprovalRequest(playnite, "Run a program when the profile Forza Wheel starts", runs));
                drawing.PictureWindow(new RequestCard(dash.AutomationRequests, null, () => now.AddSeconds(8)), "automation-card.png");
                dash.AutomationRequests[0].DenyCommand.Execute(null);
                drawing.PictureWindow(new RequestCard(dash.AutomationRequests, null, () => now.AddSeconds(70)), "automation-card-one.png");
                foreach (var waiting in dash.AutomationRequests.ToList()) waiting.DenyCommand.Execute(null);
            });
        }

        /// <summary>The Remote Play page off, ready, asked by two devices,
        /// watched by two with four devices known, paused, with its port held
        /// and without HTTPS, with paired PCs to watch, then the request card
        /// with a device's question, and the catalog and Home with it
        /// on.</summary>
        [Fact]
        public void DrawRemotePlay()
        {
            Run("remoteplay", drawing =>
            {
                const double Board = 1440 - 264, Usual = 1100 - 264, Least = 900 - 264;
                const string Url = "https://192.168.1.20:8080/play";
                var clock = new TurnedClock();
                var store = new PadForge.Services.RemotePlay.RemotePlayStore(clock);
                var sessions = new PadForge.Services.RemotePlay.RemotePlaySessions(store, clock) { On = true };
                PadForge.Services.RemotePlay.RemotePlayLine Ask(string name, string from, bool known = true, string peer = null)
                    => sessions.Ask(new PadForge.Services.RemotePlay.RemotePlayAsk(name, from, known && peer == null ? PadForge.Services.Automation.Web.WebSecrets.New() : null, peer));
                PadForge.Services.RemotePlay.RemotePlayEntry Last() => sessions.Entries[^1];

                var link = new SettingsViewModel { KnowsRemotePlay = _ => true };
                var dash = new DashboardViewModel { EnableRemotePlay = false, RemoteLink = link };
                var page = new ExtrasPage { DataContext = dash };
                var ground = drawing.Ground(page);
                dash.RemotePlay.Attach(sessions, action => action(), () => clock.Now);
                drawing.Picture(ground, "remoteplay-off.png", Board, 760, () => page.Show("RemotePlay"));

                // This PC's own Remote Play is off, and two of three paired PCs
                // can be watched from here.
                var pcs = new[] { "Living Room PC", "Office", "Alexandra’s Desktop in the Upstairs Office" }.Select((name, at) =>
                    new PadForge.Engine.RemoteLink.PeerTrust { Name = name, PublicKeyBase64 = Convert.ToBase64String(Enumerable.Repeat((byte)at, 32).ToArray()) }).ToArray();
                link.RefreshTrustedPeers(pcs, [pcs[0].FingerprintHex, pcs[2].FingerprintHex]);
                drawing.Picture(ground, "remoteplay-pcs.png", Board, 760);
                drawing.Picture(ground, "remoteplay-pcs-900.png", Least, 760);
                link.RefreshTrustedPeers(null);

                dash.EngineStateKey = "Running";
                dash.EnableRemotePlay = true;
                dash.RemotePlay.ShowAddress(Url, null, true);
                drawing.Picture(ground, "remoteplay-ready.png", Board, 760);
                dash.RemotePlay.ShowAddress(Url, null, true, "https://10.147.17.5:8080/play");
                drawing.Picture(ground, "remoteplay-zerotier.png", Board, 760, () => dash.RemotePlay.IsAway = true);
                drawing.Picture(ground, "remoteplay-zerotier-900.png", Least, 760, () => dash.RemotePlay.IsAway = false);
                var more = (Expander)page.FindName("RemotePlayMore");
                dash.RemotePlay.ShowAddress("http://192.168.1.20:8080/play", null, false);
                drawing.Picture(ground, "remoteplay-no-https.png", Board, 900, () => more.IsExpanded = true);
                more.IsExpanded = false;
                dash.RemotePlay.ShowAddress(Url, null, true);
                dash.RemotePlay.ShowHeldPort(dash.WebControllerPort);
                drawing.Picture(ground, "remoteplay-port-held.png", Board, 760);
                dash.RemotePlay.ShowHeldPort(0);

                // A phone whose answer can be kept, and a browser that brings
                // no key.
                Ask("Sam (Pixel 8)", "192.168.1.31");
                Ask("iPad", "192.168.1.44", known: false);
                drawing.Picture(ground, "remoteplay-asks.png", Board, 1000);
                drawing.Picture(ground, "remoteplay-asks-900.png", Least, 1300);
                drawing.PictureWindow(new RequestCard(dash.Requests, null, () => clock.Now.AddSeconds(8)), "remoteplay-card.png");
                dash.RemotePlay.Waiting[0].DenyCommand.Execute(null);
                drawing.PictureWindow(new RequestCard(dash.Requests, null, () => clock.Now.AddSeconds(8)), "remoteplay-card-no-key.png");
                dash.RemotePlay.Waiting[0].DenyCommand.Execute(null);

                // The devices the user decided for: one that never watched
                // since, one that watched days ago, a linked PC and a blocked one.
                void Kept(string name, string from, string peer = null)
                {
                    clock.Turn(TimeSpan.FromHours(1));
                    Ask(name, from, peer: peer);
                    sessions.Answer(Last().Id, true, true);
                    sessions.Stop(Last().Id);
                }
                Kept("Steam Deck", "192.168.1.52");
                clock.Turn(TimeSpan.FromDays(3));
                Kept("Living Room PC", "192.168.1.60", "3F9A11C08B2E7D4455AA3F9A11C08B2E7D4455AA3F9A11C08B2E7D4455AA3F9A");
                Kept("Galaxy S24", "192.168.1.71");
                sessions.SetPermission(store.Devices[^1].Id, PadForge.Services.RemotePlay.RemotePlayPermission.Never);
                clock.Turn(TimeSpan.FromHours(1));
                Ask("Sam (Pixel 8)", "192.168.1.31");
                sessions.Answer(Last().Id, true, true);
                clock.Turn(TimeSpan.FromMinutes(7));
                var tablet = Ask("iPad", "192.168.1.44", known: false);
                sessions.Answer(Last().Id, true, false);
                sessions.Lost(tablet);
                drawing.Picture(ground, "remoteplay-watched.png", Board, 1320);
                drawing.Picture(ground, "remoteplay-watched-1100.png", Usual, 1320);
                drawing.Picture(ground, "remoteplay-watched-900.png", Least, 1500);

                // The signs outside the page: the title bar with both its
                // marks at the window's least width and its usual one, the
                // note on the screen, and the tray icon at the sizes Windows
                // draws it, on a dark and on a light taskbar.
                var words = PadForge.Resources.Strings.Strings.Instance;
                void Marks(FrameworkElement bar)
                {
                    void Show(string mark, string count, int number)
                    {
                        ((Button)bar.FindName(mark)).Visibility = Visibility.Visible;
                        ((TextBlock)bar.FindName(count)).Text = number.ToString(System.Globalization.CultureInfo.CurrentCulture);
                    }
                    Show("ConnectedMark", "ConnectedMarkCount", 2);
                    Show("WatchedMark", "WatchedMarkCount", 1);
                    ((TextBlock)bar.FindName("TitleSearchShortcut")).Text = words.Key_Control + " K";
                    var pill = (PadForge.Views.Controls.ProfilePill)bar.FindName("TitleProfilePill");
                    ((FrameworkElement)pill.FindName("PillBorder")).DataContext = new SettingsViewModel { ActiveProfileInfo = "Forza Horizon 5, both wheels and the shifter" };
                }
                drawing.PictureWindow(TitleBarWindow(900, Marks), "remoteplay-titlebar-900.png");
                drawing.PictureWindow(TitleBarWindow(1100, Marks), "remoteplay-titlebar-1100.png");
                FlyoutLine(drawing, "remoteplay-note.png", f => f.ShowWatched(string.Format(words.Main_Watched_Format, "Sam (Pixel 8)")));
                var bars = new StackPanel();
                using (var own = System.Drawing.Icon.ExtractAssociatedIcon(Path.Combine(AppContext.BaseDirectory, "PadForge.exe")))
                using (var watched = MainWindow.WatchedIcon(own))
                {
                    foreach (var taskbar in new[] { Color.FromRgb(0x1C, 0x1C, 0x1C), Color.FromRgb(0xEE, 0xEE, 0xEE) })
                    {
                        var row = new StackPanel { Orientation = Orientation.Horizontal, Background = new SolidColorBrush(taskbar) };
                        foreach (int size in new[] { 16, 20, 24, 32, 64 })
                            foreach (var icon in new[] { own, watched })
                                row.Children.Add(new Image
                                {
                                    Width = size, Height = size, Margin = new Thickness(8), VerticalAlignment = VerticalAlignment.Center,
                                    Source = System.Windows.Interop.Imaging.CreateBitmapSourceFromHIcon(icon.Handle, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions()),
                                });
                        bars.Children.Add(row);
                    }
                    drawing.PictureControl(bars, "remoteplay-tray.png");
                }

                drawing.Picture(ground, "remoteplay-catalog.png", Board, 1180, () => page.Show(null));
                // Home lists the extras in use once there is a controller.
                dash.SlotSummaries.Add(new SlotSummary(0) { SlotNumber = 1 });
                var home = new HomePage { DataContext = dash };
                drawing.Picture(drawing.Ground(home), "remoteplay-home.png", Board, 900);

                sessions.Pause(TimeSpan.FromHours(4));
                drawing.Picture(ground, "remoteplay-paused.png", Board, 1100, () => page.Show("RemotePlay"));
            });
        }

        /// <summary>The window that shows another PC, out of its window: the
        /// steps to the picture, each end, the picture with each note, then the
        /// bar of full screen and the flyout. At the size it opens with on a
        /// display of 1920 by 1080, and at its least.</summary>
        [Fact]
        public void DrawWatchWindow()
        {
            Run("watch", drawing =>
            {
                const string Pc = "Living Room PC", LongName = "Alexandra’s Desktop in the Upstairs Office";
                const string Displays = """ "displays":[{"id":"\\\\.\\DISPLAY1","width":2560,"height":1440,"main":true},{"id":"\\\\.\\DISPLAY2","width":1920,"height":1080,"main":false}]""";
                var picture = AnotherDesktop();

                WatchWindow Open(string name = Pc)
                {
                    var window = new WatchWindow(name, new PadForge.Services.RemotePlay.RemotePlayView(), 80,
                        (width, height, rate) => new LinkWatch(() => null, "aa", width, height, rate));
                    window.Open(null, null);
                    return window;
                }
                void Draw(string file, WatchWindow window, bool least = true, bool focus = false)
                {
                    var root = (FrameworkElement)window.Content;
                    window.Content = null;
                    var ground = drawing.Ground(new AdornerDecorator { Child = root });
                    if (focus) WatchWindowTests.ShowFocus(window.Picture);
                    // The title bar's buttons take their color when they load,
                    // which nothing does here.
                    ground.Measure(new Size(1321, 832));
                    foreach (var button in Descendants<Wpf.Ui.Controls.TitleBarButton>(ground)) button.RenderButtonsForeground = (Brush)drawing.App.FindResource("TextFillColorSecondaryBrush");
                    drawing.Picture(ground, "watch-" + file + ".png", 1321, 832);
                    if (least) drawing.Picture(ground, "watch-" + file + "-least.png", window.MinWidth, window.MinHeight);
                    window.Close();
                }
                void State(string file, LinkWatchState state, string says = null, string name = Pc, bool least = true)
                {
                    var window = Open(name);
                    window.Session.Follow(state);
                    if (says != null) window.Session.Hear(says);
                    Draw(file, window, least);
                }
                void Playing(string file, bool input, Action<WatchWindow> then = null, string name = Pc, bool focus = false)
                {
                    var window = Open(name);
                    window.Session.Hear("{\"type\":\"allowed\",\"input\":" + (input ? "true" : "false") + "," + Displays + "}");
                    window.Session.Follow(LinkWatchState.Watching);
                    window.Session.PictureShows();
                    window.Screen.Child = new Image { Source = picture };
                    window.Behind.Source = picture;
                    then?.Invoke(window);
                    Draw(file, window, focus: focus);
                }
                void End(string why, int seconds = 0) => Playing("end-" + why, false,
                    window => window.Session.Follow(LinkWatchState.Ended, why, seconds));

                State("connecting", LinkWatchState.Asking);
                State("waiting", LinkWatchState.Waiting, "{\"type\":\"waiting\",\"seconds\":60}");
                State("waiting-long-name", LinkWatchState.Waiting, "{\"type\":\"waiting\",\"seconds\":60}", LongName);
                State("no-path", LinkWatchState.NoPath);
                State("unsupported", LinkWatchState.Unsupported);
                State("starting", LinkWatchState.Starting, least: false);

                Playing("playing", true);
                Playing("playing-focus", true, focus: true);
                Playing("playing-not-taken", true, window => window.Session.Clicked(false));
                Playing("playing-captured", true, window => window.Session.Captured = true);
                Playing("playing-not-allowed", false);
                Playing("playing-long-name", false, name: LongName);
                Playing("playing-no-sound", true, window => window.Session.Sound = false);
                Playing("held", true, window => window.Session.Hear("{\"type\":\"held\",\"on\":true}"));
                Playing("reconnecting", true, window => window.Session.Follow(LinkWatchState.Interrupted));
                foreach (string why in new[] { "refused", "noAnswer", "blocked", "full", "busy", "stopped", "lost", "off", "noScreen", "failed" }) End(why);
                End("tooSoon", 60);
                End("paused", 3600);
                Playing("end-no-decoder", false, window => window.Session.PictureFails(WatchPlayer.NoDecoder));
                Playing("end-no-graphics", false, window => window.Session.PictureFails(WatchPlayer.NoGraphics));

                // The bar and the flyout, which are windows of their own.
                var full = Open();
                full.Session.Hear("{\"type\":\"allowed\",\"input\":true," + Displays + "}");
                full.Session.Follow(LinkWatchState.Watching);
                full.Session.PictureShows();
                var bar = (FrameworkElement)full.FullScreenBar.Child;
                full.FullScreenBar.Child = null;
                bar.DataContext = full.Session;
                bar.Width = 980;
                drawing.PictureControl(bar, "watch-bar.png");
                drawing.PictureControl(new WatchPictureSettings { DataContext = full.Session }, "watch-settings.png");
                full.Session.PictureLags(new WatchRoom(1280, 720, 60));
                drawing.PictureControl(new WatchPictureSettings { DataContext = full.Session }, "watch-settings-less.png");

                // A picture made by hand, with what comes, then with the note that
                // this PC takes less, and on a display with little room.
                WatchPictureSettings ByHand(bool comes = true)
                {
                    var flyout = new WatchPictureSettings { DataContext = full.Session };
                    if (comes) flyout.NowLine.Text = WatchSession.NowWords(new WatchShown(2560, 1440, PadForge.Engine.RemotePlay.Media.PictureCodec.Hevc), 240, 42);
                    return flyout;
                }
                full.Session.Custom = true;
                full.Session.Codec = 1;
                drawing.PictureControl(ByHand(), "watch-settings-custom.png");
                drawing.PictureControl(ByHand(comes: false), "watch-settings-custom-still.png");
                drawing.PictureControl(new Border { Width = 400, Height = 300, Child = ByHand() }, "watch-settings-custom-small.png");
                full.Session.PictureLags(new WatchRoom(1280, 720, 60));
                drawing.PictureControl(ByHand(), "watch-settings-custom-less.png");
                full.Close();
                var one = Open();
                drawing.PictureControl(new WatchPictureSettings { DataContext = one.Session }, "watch-settings-one-display.png");
                one.Close();
            });
        }

        /// <summary>Everything that can be set in the window that shows another
        /// PC, in each of its states: the bar, the flyout of the sound, and HDR in
        /// the picture's. In the dark, the light and a contrast theme, at 100 and
        /// 200 percent, in English and from right to left.</summary>
        [Fact]
        public void DrawWatchSettings()
        {
            Run("watch-settings", drawing =>
            {
                const string Plain = "{0.0.0.00000000}.{aa}", Shaped = "{0.0.0.00000000}.{bb}", Seven = "{0.0.0.00000000}.{cc}";
                var outputs = new WatchOutputs();
                var bands = new (EqBandType, float, float, float)[] { (EqBandType.LowShelf, 105f, 6.5f, 0.7f), (EqBandType.Peaking, 2200, -3.2f, 1.4f), (EqBandType.Peaking, 5400, 4, 3.5f), (EqBandType.HighShelf, 10000, -2.5f, 0.7f) }
                    .Select((b, at) => new EqBand { Type = b.Item1, FrequencyHz = b.Item2, GainDb = b.Item3, Q = b.Item4, Enabled = at != 2 }).ToList();
                var shape = new SoundShape { EqEnabled = true, EqBands = EqBandCodec.Encode(bands), EqPreampDb = -6.5, CrossfeedLevel = 9, CrossfeedCutHz = 650, CrossfeedFeedDb = 9.5 };
                outputs.Keep(Shaped, "", shape);
                outputs.Keep(Seven, "", new() { EqEnabled = true, CrossfeedLevel = 2, LimiterEnabled = false });
                var window = new WatchWindow("Living Room PC", new PadForge.Services.RemotePlay.RemotePlayView(), 80, (width, height, rate) => new LinkWatch(() => null, "aa", width, height, rate), outputs: outputs);
                window.Open(null, null);
                window.Session.Hear("{\"type\":\"allowed\",\"input\":true}");
                window.Session.Follow(LinkWatchState.Watching);
                window.Session.PictureShows();
                var bar = (FrameworkElement)window.FullScreenBar.Child;
                window.FullScreenBar.Child = null;
                bar.Width = 980;
                TextDirection.Start();
                var (highContrast, contrast, culture) = (ThemeManager.HighContrastOn, EmberTheme.Contrast, System.Globalization.CultureInfo.CurrentUICulture);

                void Draw(string theme, string language, int scale)
                {
                    var at = new Drawing(drawing.Folder, scale, Dispatcher.CurrentDispatcher) { App = drawing.App };
                    PadForge.Resources.Strings.Strings.ChangeCulture(System.Globalization.CultureInfo.GetCultureInfo(language));
                    window.Session.RefreshText();
                    var flow = language == "ar" ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
                    void One(string state, FrameworkElement control, double width = double.NaN, double height = double.NaN)
                    {
                        (control.DataContext, control.VerticalAlignment) = (window.Session, VerticalAlignment.Top);
                        // What the program gives a window (UiLanguage.Declare).
                        var ground = at.Ground(new Border { Padding = new Thickness(16), Child = new Border { Width = width, Height = height, Child = control } });
                        (ground.FlowDirection, ground.Language) = (flow, PadForge.Common.UiLanguage.Declared(System.Globalization.CultureInfo.GetCultureInfo(language)));
                        var frame = new Window { Content = new Border { Child = ground }, SizeToContent = SizeToContent.WidthAndHeight, WindowStyle = WindowStyle.None, FlowDirection = FlowDirection.LeftToRight };
                        TextDirection.SetWatch(frame, flow == FlowDirection.RightToLeft);
                        at.PictureWindow(frame, $"set-{theme}-{language}-{scale * 100}-{state}.png");
                    }
                    var output = window.Session.Output;
                    One("bar", bar);
                    ((Border)bar.Parent).Child = null;
                    One("sound-plain", Of(Plain, "Headphones (WH-1000XM5)", 2));
                    One("sound-shaped", Of(Shaped, "Headphones (WH-1000XM5)", 2, "Preamp: -6.5 dB\nFilter 1: ON LSC Fc 105 Hz Gain 6.5 dB Q 0.7\nFilter 2: ON PK Fc 2200 Hz Gain -3.2 dB Q 1.4\nFilter 3: OFF PK Fc 5400 Hz Gain 4 dB Q 3.5"));
                    One("sound-small", Of(Shaped, "Headphones (WH-1000XM5)", 2), 460, 280);
                    One("sound-narrow", Of(Shaped, "Headphones (WH-1000XM5)", 2), 460);
                    One("sound-seven", Of(Seven, "Speakers (High Definition Audio Device)", 8));
                    window.Session.HdrNow = () => (false, false);
                    window.Session.RefreshText();
                    One("picture-hdr-not-here", new WatchPictureSettings());
                    window.Session.HdrNow = () => (true, false);
                    window.Session.RefreshText();
                    One("picture-hdr-not-there", new WatchPictureSettings());
                    window.Session.HdrNow = null;

                    WatchSoundSettings Of(string id, string name, int channels, string import = null)
                    {
                        output.Take(id, name, channels);
                        if (import != null) output.Shape.ImportText(import, "64 Audio U12t.txt");
                        return new WatchSoundSettings();
                    }
                }
                try
                {
                    var none = new WatchWindow("Living Room PC", new PadForge.Services.RemotePlay.RemotePlayView { Sound = false, Channels = 6 }, 80, (width, height, rate) => new LinkWatch(() => null, "aa", width, height, rate), outputs: outputs);
                    drawing.PictureControl(new WatchSoundSettings { DataContext = none.Session }, "set-no-output.png");
                    none.Close();
                    Draw("dark", "en", 1);
                    Draw("dark", "ar", 2);
                    ThemeManager.Apply(1, null);
                    Draw("light", "en", 2);
                    Draw("light", "ar", 1);
                    static Color Hex(string hex) => (Color)ColorConverter.ConvertFromString(hex);
                    ThemeManager.HighContrastOn = () => true;
                    // Windows' Desert, whose colors WPF UI takes where no contrast theme is on.
                    EmberTheme.Contrast = () => new EmberTheme.ContrastColors(Hex("#FFFAEF"), Hex("#3D3D3D"), Hex("#676767"), Hex("#903909"), Hex("#FFF5E3"), Hex("#202020"));
                    ThemeManager.Apply(0, null);
                    Draw("contrast", "en", 1);
                    Draw("contrast", "ar", 2);
                }
                finally
                {
                    (ThemeManager.HighContrastOn, EmberTheme.Contrast) = (highContrast, contrast);
                    PadForge.Resources.Strings.Strings.ChangeCulture(culture);
                    ThemeManager.Apply(2, null);
                    PageRenderDump.ApplyTheme(ApplicationTheme.Dark);
                    EmberTheme.ApplyAccent();
                    window.Close();
                }
            });
        }

        /// <summary>The equalizer on the controller's page, with a band that is
        /// off, in the dark, the light and a contrast theme: its curve is the
        /// one the window above has.</summary>
        [Fact]
        public void DrawTheControllersEqualizer()
        {
            Run("pad-equalizer", drawing =>
            {
                var (highContrast, contrast) = (ThemeManager.HighContrastOn, EmberTheme.Contrast);
                void One(string theme)
                {
                    var vm = new PadViewModel(0);
                    vm.DeviceConfig.AudioEqEnabled = true;
                    vm.DeviceConfig.AudioEqBands = EqBandCodec.Encode(new[]
                    {
                        new EqBand { Type = EqBandType.LowShelf, FrequencyHz = 105, GainDb = 6.5f, Q = 0.7f },
                        new EqBand { FrequencyHz = 2200, GainDb = -3.2f, Q = 1.4f },
                        new EqBand { FrequencyHz = 5400, GainDb = 4, Q = 3.5f, Enabled = false },
                    });
                    vm.RefreshEqBands();
                    var page = new PadPage { DataContext = vm };
                    var ground = drawing.Ground(page);
                    // The page opens on its mappings and makes a section's parts
                    // with the section's first layout.
                    void Lay()
                    {
                        ground.Measure(new Size(1200, 1200));
                        ground.Arrange(new Rect(0, 0, 1200, 1200));
                        PageRenderDump.Settle(Dispatcher.CurrentDispatcher);
                    }
                    Lay();
                    vm.SelectedConfigTab = 7;
                    Lay();
                    var card = (Expander)page.FindName("ParametricEqFoldCard");
                    drawing.Picture(ground, $"pad-equalizer-{theme}.png", 1200, 1200, () =>
                    {
                        card.Visibility = ((UIElement)page.FindName("TabAudio")).Visibility = Visibility.Visible;
                        card.IsExpanded = true;
                    });
                    // A card's fold is the app's and outlives the page.
                    card.IsExpanded = false;
                }
                try
                {
                    One("dark");
                    ThemeManager.Apply(1, null);
                    One("light");
                    static Color Hex(string hex) => (Color)ColorConverter.ConvertFromString(hex);
                    ThemeManager.HighContrastOn = () => true;
                    EmberTheme.Contrast = () => new EmberTheme.ContrastColors(Hex("#FFFAEF"), Hex("#3D3D3D"), Hex("#676767"), Hex("#903909"), Hex("#FFF5E3"), Hex("#202020"));
                    ThemeManager.Apply(0, null);
                    One("contrast");
                }
                finally
                {
                    (ThemeManager.HighContrastOn, EmberTheme.Contrast) = (highContrast, contrast);
                    ThemeManager.Apply(2, null);
                }
            });
        }

        /// <summary>The documentation's three pictures of another PC on this
        /// one: the window that shows it, its full screen with the bar at the
        /// top edge, and the Remote Play page with a paired PC to watch. They
        /// need a second PC that is on, so no capture of one PC can take
        /// them, and tools/capture_all.ps1 runs this in their place
        /// (Capture-WatchShots). They wear the theme of the capture. What the
        /// other PC shows are the two scenes that recipe leaves in the folder,
        /// watch-desk.png and watch-drive.png, and a plain drawn desktop where
        /// one is missing.</summary>
        [Fact]
        public void DrawWatchShots()
        {
            Run("watch-shots", drawing =>
            {
                BitmapSource Scene(string name)
                {
                    string file = Path.Combine(drawing.Folder, "watch-" + name + ".png");
                    if (!File.Exists(file)) return AnotherDesktop();
                    var scene = new BitmapImage();
                    scene.BeginInit();
                    scene.CacheOption = BitmapCacheOption.OnLoad;
                    scene.UriSource = new Uri(file);
                    scene.EndInit();
                    scene.Freeze();
                    return scene;
                }
                WatchWindow Watching(BitmapSource picture)
                {
                    var window = new WatchWindow("Living Room PC", new PadForge.Services.RemotePlay.RemotePlayView(), 80,
                        (width, height, rate) => new LinkWatch(() => null, "aa", width, height, rate));
                    window.Open(null, null);
                    window.Session.Hear("""{"type":"allowed","input":true,"displays":[{"id":"\\\\.\\DISPLAY1","width":2560,"height":1600,"main":true}]}""");
                    window.Session.Follow(LinkWatchState.Watching);
                    window.Session.PictureShows();
                    window.Screen.Child = new Image { Source = picture };
                    window.Behind.Source = picture;
                    return window;
                }

                PadForge.Common.Themes.ThemeManager.Apply(2, "Starter:sonic-blue-blur");
                try
                {
                    var window = Watching(Scene("desk"));
                    var root = (FrameworkElement)window.Content;
                    window.Content = null;
                    var ground = drawing.Ground(new AdornerDecorator { Child = root });
                    ground.Measure(new Size(1321, 832));
                    foreach (var button in Descendants<Wpf.Ui.Controls.TitleBarButton>(ground)) button.RenderButtonsForeground = (Brush)drawing.App.FindResource("TextFillColorSecondaryBrush");
                    drawing.Picture(ground, "remote-play-watch-window.png", 1321, 832);
                    window.Close();

                    // Full screen: the picture over the whole display, and the
                    // bar, a popup, in the middle of its top edge.
                    var full = Watching(Scene("drive"));
                    var bar = (FrameworkElement)full.FullScreenBar.Child;
                    full.FullScreenBar.Child = null;
                    bar.DataContext = full.Session;
                    bar.Width = 980;
                    bar.HorizontalAlignment = HorizontalAlignment.Center;
                    bar.VerticalAlignment = VerticalAlignment.Top;
                    var display = new Grid { Background = Brushes.Black };
                    display.Children.Add(new Image { Source = Scene("drive") });
                    display.Children.Add(bar);
                    drawing.Picture(drawing.Ground(display), "remote-play-watch-fullscreen.png", 1706, 960);
                    full.Close();

                    // The page, with the paired PC on and its Remote Play on.
                    var clock = new TurnedClock();
                    var sessions = new PadForge.Services.RemotePlay.RemotePlaySessions(new PadForge.Services.RemotePlay.RemotePlayStore(clock), clock) { On = true };
                    var link = new SettingsViewModel { KnowsRemotePlay = _ => true };
                    var dash = new DashboardViewModel { EnableRemotePlay = true, EngineStateKey = "Running", RemoteLink = link };
                    dash.RemotePlay.Attach(sessions, action => action(), () => clock.Now);
                    dash.RemotePlay.ShowAddress("https://192.168.1.20:8080/play", null, true);
                    var pc = new PadForge.Engine.RemoteLink.PeerTrust { Name = "Living Room PC", PublicKeyBase64 = Convert.ToBase64String(Enumerable.Repeat((byte)0x4C, 32).ToArray()) };
                    link.RefreshTrustedPeers([pc], [pc.FingerprintHex]);
                    var page = new ExtrasPage { DataContext = dash };
                    var host = new Grid();
                    host.Children.Add(new PadForge.Controls.ThemeBackdrop { IsWhole = false, Source = PadForge.Common.Themes.ThemeManager.Picture });
                    host.Children.Add(page);
                    drawing.Picture(drawing.Ground(host), "remote-play-watch-card.png", 1443, 720, () => page.Show("RemotePlay"));
                }
                finally { PadForge.Common.Themes.ThemeManager.Apply(2, null); }
            });
        }

        /// <summary>Something like another PC's desktop with a game on it, to
        /// see the window's own parts against.</summary>
        private static BitmapSource AnotherDesktop()
        {
            var drawing = new DrawingVisual();
            using (var context = drawing.RenderOpen())
            {
                context.DrawRectangle(new LinearGradientBrush(Color.FromRgb(0x2E, 0x6B, 0xA8), Color.FromRgb(0xF2, 0xB2, 0x6B), 90), null, new Rect(0, 0, 1280, 720));
                context.DrawEllipse(Brushes.LightYellow, null, new Point(980, 300), 60, 60);
                context.DrawRectangle(new SolidColorBrush(Color.FromRgb(0x2F, 0x5D, 0x3A)), null, new Rect(0, 520, 1280, 200));
                context.DrawRectangle(new SolidColorBrush(Color.FromRgb(0xC2, 0x3B, 0x2A)), null, new Rect(300, 420, 260, 130));
                context.DrawRectangle(Brushes.White, null, new Rect(40, 40, 300, 60));
            }
            var picture = new RenderTargetBitmap(1280, 720, 96, 96, PixelFormats.Pbgra32);
            picture.Render(drawing);
            picture.Freeze();
            return picture;
        }

        /// <summary>Get Profiles on each tab, drawn from a window shown off
        /// every screen and never activated: a window has no picture until it
        /// is shown. Community stays cold, since its other states reach the
        /// network.</summary>
        [Fact]
        public void DrawGetProfiles()
        {
            Run("get-profiles", drawing =>
            {
                var settings = new SettingsViewModel { EnableCommunityConfigLookup = false };
                foreach (var tab in new[] { GetProfilesTab.Starters, GetProfilesTab.Community, GetProfilesTab.File })
                {
                    var dialog = new GetProfilesDialog(settings, tab);
                    drawing.PictureWindow(dialog, "get-profiles-" + tab.ToString().ToLowerInvariant() + ".png");
                }
            });
        }

        /// <summary>The Settings boards' page: each group, the Battery Alerts
        /// More row and HidHide Options open, the search for "notify" and a
        /// search that matches nothing, with the boards' data: HidHide,
        /// HIDMaestro and BthPS3 installed, MIDI on Windows' own API, no
        /// SteamVR, and analog keyboards and Bliss-Box adapters on with
        /// nothing found. The switches that reach a static put it back
        /// after.</summary>
        [Fact]
        public void DrawSettings()
        {
            Run("settings", drawing =>
            {
                bool analog = PadForge.Common.Input.AnalogKeyboardRuntime.Enabled;
                bool bliss = PadForge.Common.Input.BlissBoxRuntime.Enabled;
                bool screens = PadForge.Common.Input.KeyboardScreensRuntime.Enabled;
                bool gkeys = PadForge.Common.Input.LogitechGKeysRuntime.Enabled;
                bool handheld = PadForge.Common.Input.HandheldButtonRegistry.FeatureEnabled;
                bool falcon = PadForge.Common.Input.Falcon.FalconRuntime.Enabled;
                try
                {
                    var vm = new SettingsViewModel
                    {
                        IsHidHideInstalled = true, HidHideVersion = "1.5.230",
                        IsHIDMaestroInstalled = true, HIDMaestroVersion = "2.1.0",
                        IsBthPS3Installed = true,
                        AnalogKeyboardsEnabled = true, BlissBoxEnabled = true, KeyboardScreensEnabled = true,
                        SettingsFilePath = @"D:\Tools\PadForge\PadForge.xml",
                        ApplicationVersion = "6.0.0", RuntimeVersion = "10.0.13", SdlVersion = "3.5.0",
                    };
                    vm.ActiveMidiApi = PadForge.Common.Input.MidiApiKind.InBox;
                    vm.AnalogKeyboardsStatus = PadForge.Resources.Strings.Strings.Instance.Settings_AnalogKeyboardsStatus_None;
                    vm.BlissBoxStatus = PadForge.Resources.Strings.Strings.Instance.Settings_BlissBoxStatus_None;
                    vm.VersionNumber = "6.0.0";
                    vm.SetUpdateStatus(() => "PadForge 6.0.0 is up to date.", upToDate: true);

                    var page = new SettingsPage { DataContext = vm };
                    var ground = drawing.Ground(page);
                    drawing.Step("the page is made");
                    // A page beside the sidebar of 264: the board's 1440 frame here,
                    // then the window's own 1100 and its least, 900.
                    double width = 1440 - 264, height = 1000 - 52;

                    foreach (SettingsGroup group in Enum.GetValues(typeof(SettingsGroup)))
                    {
                        string file = "settings-" + group.ToString().ToLowerInvariant() + ".png";
                        drawing.Picture(ground, file, width, height, () => vm.SelectedSettingsGroup = group);
                        if (group == SettingsGroup.Input)
                        {
                            // The More row open, and closed again after, since its
                            // state is the app's and outlives the page.
                            var more = (Expander)page.FindName("BatteryMore");
                            drawing.Picture(ground, "settings-input-more.png", width, height, () => more.IsExpanded = true);
                            more.IsExpanded = false;
                        }
                        if (group == SettingsGroup.Drivers)
                        {
                            var options = (Expander)page.FindName("HidHideOptions");
                            drawing.Picture(ground, "settings-drivers-options.png", width, height, () => options.IsExpanded = true);
                            options.IsExpanded = false;
                        }
                        if (group == SettingsGroup.Data)
                        {
                            // What Is Sent open: the full account under it.
                            var sent = (System.Windows.Controls.Primitives.ToggleButton)page.FindName("WhatIsSentToggle");
                            drawing.Picture(ground, "settings-data-sent.png", width, height, () => sent.IsChecked = true);
                            sent.IsChecked = false;
                            // The Diagnostics card whole (#597): Record a Problem
                            // while it runs, and its More row open with Keep the
                            // Last 60 Seconds on, which shows Save beside it.
                            var diagnostics = (Expander)page.FindName("DiagnosticsMore");
                            drawing.Picture(ground, "settings-data-diagnostics.png", width, 3600, () =>
                            {
                                diagnostics.IsExpanded = true;
                                vm.ProblemRecordingKeepLastMinute = true;
                                vm.IsProblemRecording = true;
                                vm.ProblemRecordingElapsed = "1:42, 3.4 MB";
                            });
                            // The board's card (#600): More open with What to
                            // Record all on and Keep the Last 60 Seconds on, no
                            // recording running.
                            vm.IsProblemRecording = false;
                            drawing.Picture(ground, "settings-data-diagnostics-board.png", width, 3600);
                            diagnostics.IsExpanded = false;
                            vm.ProblemRecordingKeepLastMinute = false;
                            vm.ProblemRecordingStatus = PadForge.Resources.Strings.Strings.Instance.Settings_RecordProblem_Waiting;
                            drawing.Picture(ground, "settings-data-diagnostics-waiting.png", width, 3600);
                            vm.ProblemRecordingStatus = string.Empty;
                        }
                    }

                    // The window's own width, and its least, where the groups stand
                    // over the cards.
                    double usual = 1100 - 264, narrow = 900 - 264, tall = 1400 - TitleBar;
                    drawing.Picture(ground, "settings-general-1100.png", usual, tall, () => vm.SelectedSettingsGroup = SettingsGroup.General);
                    drawing.Picture(ground, "settings-hardware-1100.png", usual, tall, () => vm.SelectedSettingsGroup = SettingsGroup.Hardware);
                    drawing.Picture(ground, "settings-general-900.png", narrow, tall, () => vm.SelectedSettingsGroup = SettingsGroup.General);
                    drawing.Picture(ground, "settings-hardware-900.png", narrow, tall, () => vm.SelectedSettingsGroup = SettingsGroup.Hardware);
                    drawing.Picture(ground, "settings-drivers-900.png", narrow, tall, () => vm.SelectedSettingsGroup = SettingsGroup.Drivers);

                    // The Hardware card as the window lays it out, rounded to
                    // device pixels, with the lines of the 6.0.0 screenshots:
                    // the Keyboard Screens' three and the Falcon's.
                    drawing.Picture(ground, "settings-hardware-rounded.png", width, height, () =>
                    {
                        var s = PadForge.Resources.Strings.Strings.Instance;
                        page.UseLayoutRounding = true;
                        vm.NovintFalconEnabled = true;
                        vm.KeyboardScreensStatus = "Arx Control: " + s.KeyboardScreens_Status_ArxNoLibrary + "\n"
                            + "S.T.R.I.K.E. 7: " + s.KeyboardScreens_Status_Strike7NoLibrary + "\n"
                            + "Keyboard Screens: " + s.KeyboardScreens_Status_NotFound;
                        vm.FalconStatus = s.Falcon_Status_NoSdk;
                        vm.SelectedSettingsGroup = SettingsGroup.Hardware;
                    });
                    page.UseLayoutRounding = false;
                    vm.NovintFalconEnabled = false;
                    vm.KeyboardScreensStatus = vm.FalconStatus = string.Empty;

                    // The Updates card before any check, and with an update waiting.
                    drawing.Picture(ground, "settings-updates-unchecked.png", width, height, () =>
                    {
                        vm.SelectedSettingsGroup = SettingsGroup.General;
                        vm.SetUpdateStatus(null);
                    });
                    drawing.Picture(ground, "settings-updates-waiting.png", width, height, () =>
                    {
                        vm.IsUpdateAvailable = true;
                        vm.SetUpdateStatus(() => "PadForge 6.0.1 is available.");
                    });
                    drawing.Picture(ground, "settings-updates-waiting-900.png", narrow, tall);
                    vm.IsUpdateAvailable = false;
                    vm.SetUpdateStatus(() => "PadForge 6.0.0 is up to date.", upToDate: true);

                    // The Controller Database row after a first download, with
                    // its More open on the user's own rows (#600 item 49), as the
                    // Database board draws it.
                    var databaseMore = (Expander)page.FindName("ControllerDatabaseMore");
                    var savedMine = PadForge.Common.Input.ControllerDatabaseMine.Current;
                    PadForge.Common.Input.ControllerDatabaseMine.Current = PadForge.Common.Input.ControllerDatabaseMine.FromData(new[]
                    {
                        new PadForge.Services.ControllerDatabaseMineData { Added = "2026-11-24T14:17:35Z", Text = "030000004f04000002b4000000000000,T.16000M,a:b0,b:b1,leftx:a0,lefty:a1,platform:Windows," },
                        new PadForge.Services.ControllerDatabaseMineData { Added = "2026-11-24T14:17:35Z", Text = "030000000d0f00009200000000000000,Arcade Stick,a:b1,b:b2,platform:Windows," },
                        new PadForge.Services.ControllerDatabaseMineData { Added = "2026-11-24T14:17:35Z", Text = "050000004c050000e60c000000006800,DualSense,a:b1,b:b2,platform:Windows," },
                    }, out _);
                    drawing.Picture(ground, "settings-updates-database.png", width, 2300, () =>
                    {
                        vm.SetControllerDatabaseStatus(() => "Built in: 602 mappings, community copy of 2026-09-24. Downloaded 2026-11-24: 64 new rows, 0 changed.");
                        vm.SetControllerDatabaseResult(() => PadForge.Resources.Strings.Strings.Instance.ControllerDatabase_InUseAtOnce);
                        vm.SetControllerDatabaseMine(() => string.Format(PadForge.Resources.Strings.Strings.Instance.ControllerDatabase_Rows_Format, 3),
                            () => System.Threading.Tasks.Task.CompletedTask, _ => System.Threading.Tasks.Task.FromResult(0));
                        databaseMore.IsExpanded = true;
                    });
                    databaseMore.IsExpanded = false;
                    vm.SetControllerDatabaseResult(null);
                    PadForge.Common.Input.ControllerDatabaseMine.Current = savedMine;
                    vm.RaiseControllerDatabaseMine();

                    // The search, and a search with no match.
                    drawing.Picture(ground, "settings-search-notify.png", width, height, () => vm.SettingsSearchText = "notify");
                    drawing.Picture(ground, "settings-search-none.png", width, height, () => vm.SettingsSearchText = "xyz");
                    vm.SettingsSearchText = string.Empty;
                }
                finally
                {
                    PadForge.Common.Input.AnalogKeyboardRuntime.Enabled = analog;
                    PadForge.Common.Input.BlissBoxRuntime.Enabled = bliss;
                    PadForge.Common.Input.KeyboardScreensRuntime.Enabled = screens;
                    PadForge.Common.Input.LogitechGKeysRuntime.Enabled = gkeys;
                    PadForge.Common.Input.HandheldButtonRegistry.FeatureEnabled = handheld;
                    PadForge.Common.Input.Falcon.FalconRuntime.Enabled = falcon;
                }
            });
        }

        /// <summary>The themes (#591): Settings' General group with the
        /// gallery under Dark, at the window's least width, under a dark and
        /// a light starter and under Light, each on a page built under that
        /// look. Then the builder as it opens, with a picture and a color's
        /// picker open, and with the Steam search while its switch is off,
        /// and the profile dialog with the game look's switch and with a
        /// look whose picture is not on this PC. The dark look comes back
        /// after.</summary>
        [Fact]
        public void DrawThemes()
        {
            Run("themes", drawing =>
            {
                string looks = Path.Combine(drawing.Folder, "looks-" + Guid.NewGuid().ToString("N"));
                var storeBefore = PadForge.Common.Themes.GameLooks.Store;
                try
                {
                    double width = 1440 - 264, height = 1000 - 52, narrow = 900 - 264;
                    void Settings(string file, int index, string id, double across, double down)
                    {
                        PadForge.Common.Themes.ThemeManager.Apply(index, id);
                        var vm = new SettingsViewModel
                        {
                            SettingsFilePath = @"D:\Tools\PadForge\PadForge.xml",
                            ApplicationVersion = "6.0.0", RuntimeVersion = "10.0.13", SdlVersion = "3.5.0",
                        };
                        vm.VersionNumber = "6.0.0";
                        vm.SetUpdateStatus(() => "PadForge 6.0.0 is up to date.", upToDate: true);
                        vm.SetTheme(index, id);
                        vm.SelectedSettingsGroup = SettingsGroup.General;
                        var host = new Grid();
                        host.Children.Add(new PadForge.Controls.ThemeBackdrop { IsWhole = false, Source = PadForge.Common.Themes.ThemeManager.Picture });
                        var page = new SettingsPage { DataContext = vm };
                        host.Children.Add(page);
                        // The gallery lists its tiles when it loads, which a page
                        // outside a window never does: it is told here, and let go after.
                        var gallery = (PadForge.Views.Controls.ThemeGallery)page.FindName("ThemeGalleryView");
                        gallery.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
                        try { drawing.Picture(drawing.Ground(host), file, across, down); }
                        finally { gallery.RaiseEvent(new RoutedEventArgs(FrameworkElement.UnloadedEvent)); }
                    }
                    Settings("themes-settings-dark.png", 2, null, width, height);
                    Settings("themes-settings-dark-900.png", 2, null, narrow, 1400 - TitleBar);
                    Settings("themes-settings-night-run.png", 2, "Starter:sonic-night-run", width, height);
                    Settings("themes-settings-map.png", 2, "Starter:rings-map-of-middle-earth", width, height);
                    Settings("themes-settings-light.png", 1, null, width, height);
                    PadForge.Common.Themes.ThemeManager.Apply(2, null);

                    // A wide picture and a logo, made here: a dusk sky over a dark hill, and a white wordmark's bar.
                    BitmapSource Made(int across, int down, Func<double, double, Color> paint)
                    {
                        var pixels = new byte[across * down * 4];
                        for (int y = 0; y < down; y++)
                        {
                            for (int x = 0; x < across; x++)
                            {
                                Color c = paint((x + 0.5) / across, (y + 0.5) / down);
                                int i = (y * across + x) * 4;
                                pixels[i] = c.B;
                                pixels[i + 1] = c.G;
                                pixels[i + 2] = c.R;
                                pixels[i + 3] = c.A;
                            }
                        }
                        var made = BitmapSource.Create(across, down, 96, 96, PixelFormats.Bgra32, null, pixels, across * 4);
                        made.Freeze();
                        return made;
                    }
                    var photo = Made(960, 310, (x, y) => y > 0.62 + 0.12 * Math.Sin(x * 9)
                        ? Color.FromRgb(0x14, 0x10, 0x24)
                        : Color.FromRgb((byte)(40 + 200 * y), (byte)(30 + 90 * y), (byte)(120 - 60 * y)));
                    var logo = Made(300, 80, (x, y) => y > 0.3 && y < 0.7 ? Colors.White : Colors.Transparent);

                    var off = new SettingsViewModel { EnableCommunityConfigLookup = false };
                    drawing.PictureWindow(new ThemeBuilderDialog(null, off), "themes-builder-new.png");
                    var withPicture = new ThemeBuilderDialog(null, off);
                    drawing.PictureWindow(withPicture, "themes-builder-picture.png", () =>
                    {
                        withPicture.NameBox.Text = "Dusk";
                        withPicture.TakePicture(photo, logo, "Picture: made for this drawing.");
                        // The accent's swatch opens the picker.
                        withPicture.ColorRows.Children.OfType<PadForge.Controls.SettingRow>().ElementAt(1)
                            .Children.OfType<StackPanel>().Single().Children.OfType<System.Windows.Controls.Primitives.ToggleButton>().Single().IsChecked = true;
                        // The look follows a change a moment after it, so a drag of a slider puts on one look.
                        PageRenderDump.Settle(withPicture.Dispatcher);
                    });
                    var search = new ThemeBuilderDialog(null, off);
                    drawing.PictureWindow(search, "themes-builder-game-off.png", () =>
                        search.FromGameButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent)));
                    PadForge.Common.Themes.ThemeManager.SetPreview(null);

                    // The Community tab's result pane with the game look's switch. Its real states reach the
                    // network, so the pane is put in that state by hand.
                    const System.Reflection.BindingFlags hidden = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
                    var panel = new CommunityConfigsPanel { Width = 1100, Height = 560 };
                    typeof(CommunityConfigsPanel).GetField("_selectedGame", hidden).SetValue(panel, new WorkshopGameItem { AppId = 620, Name = "Portal 2" });
                    var states = typeof(CommunityConfigsPanel).GetNestedType("WsState", System.Reflection.BindingFlags.NonPublic);
                    typeof(CommunityConfigsPanel).GetMethod("SetState", hidden).Invoke(panel, new[] { Enum.Parse(states, "Browse") });
                    typeof(CommunityConfigsPanel).GetMethod("SetManifestPanel", hidden).Invoke(panel, new object[] { panel.FindName("ManifestResultPanel") });
                    drawing.PictureControl(panel, "themes-import-look.png");

                    // The profile dialog: the look offered, and a look worn whose picture is not on this PC.
                    PadForge.Common.Themes.GameLooks.Store = new PadForge.Common.Themes.GameLookStore(looks);
                    var art = new PadForge.Common.Themes.SteamGameArt(() => false,
                        new PadForge.SteamWorkshop.Cache.SteamWorkshopCache(Path.Combine(looks, "cache")));
                    var offered = new ProfileDialog();
                    offered.LoadForEdit("Portal 2 (Workshop)", new[] { @"D:\SteamLibrary\steamapps\common\Portal 2\portal2.exe" });
                    offered.OfferGameLook(620, "Portal 2", null, art);
                    drawing.PictureWindow(offered, "themes-profile-look.png");
                    var worn = new ProfileDialog();
                    worn.LoadForEdit("Portal 2 (Workshop)", new[] { @"D:\SteamLibrary\steamapps\common\Portal 2\portal2.exe" });
                    worn.OfferGameLook(620, "Portal 2", new ProfileGameLook
                    {
                        AppId = 620, Game = "Portal 2", Background = "#0A1020", Accent = "#3399FF", Secondary = "#FFAA33", Attention = "#FFE066",
                    }, art);
                    drawing.PictureWindow(worn, "themes-profile-look-missing.png");
                }
                finally
                {
                    PadForge.Common.Themes.GameLooks.Store = storeBefore;
                    PadForge.Common.Themes.ThemeManager.SetPreview(null);
                    PadForge.Common.Themes.ThemeManager.Apply(2, null);
                    PageRenderDump.ApplyTheme(ApplicationTheme.Dark);
                    PadForge.Common.EmberTheme.ApplyAccent();
                    try { if (Directory.Exists(looks)) Directory.Delete(looks, recursive: true); }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
                }
            });
        }

        /// <summary>The colorways: a controller's 3D view with the picker in
        /// a colorway of the user's, at the page's width in the window's own
        /// size, the 2D view, the open list with its pictures from its first
        /// line and from the user's files on, and the builder as it opens,
        /// with a picture and a color's picker open, on a file, for a
        /// controller without a layout and on a low screen.</summary>
        [Fact]
        public void DrawColorways()
        {
            Run("colorways", drawing =>
            {
                string folder = Path.Combine(drawing.Folder, "shells-" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(folder);
                var before = PadForge.Common.Shells.UserShells.SaveRegistry();
                try
                {
                    var night = ColorwayTests.Mine("Midnight Copper");
                    night.Colors = new Dictionary<string, Color>(StringComparer.OrdinalIgnoreCase)
                    {
                        ["shell"] = Color.FromRgb(0x1C, 0x24, 0x48), ["grips"] = Color.FromRgb(0x12, 0x18, 0x34), ["back"] = Color.FromRgb(0x12, 0x18, 0x34),
                        ["triggers"] = Color.FromRgb(0xB8, 0x73, 0x33), ["bumpers"] = Color.FromRgb(0xB8, 0x73, 0x33), ["dpad"] = Color.FromRgb(0xB8, 0x73, 0x33),
                    };
                    string file = ColorwayTests.Write(folder, "midnight-copper.pfshell", night);
                    PadForge.Common.Shells.UserShells.LoadRegistry(new[]
                    {
                        new PadForge.Common.Shells.UserShells.Entry("Lost Colorway", "XboxSeries", Path.Combine(folder, "lost.pfshell")),
                    });
                    string id = PadForge.Common.Shells.UserShells.Register(file, out _).Id;

                    var pad = new PadViewModel(0) { OutputType = VirtualControllerType.Xbox, ProfileId = "xbox-series-xs" };
                    pad.SetModelAppearance("XboxSeries", id);
                    drawing.Wait(PadForge.Common.Shells.ShellLook.Prepare("XboxSeries", id));
                    var view = new ControllerModelView();
                    view.Bind(pad);
                    // The window's own size: 1100 less the sidebar.
                    drawing.Picture(drawing.Ground(view), "colorway-view.png", 1100 - 264, 430);

                    var picker = (ComboBox)view.FindName("AppearancePicker");
                    var menu = (PadForge.Views.Controls.ColorwayMenu)view.FindName("Colorways");
                    var clock = System.Diagnostics.Stopwatch.StartNew();
                    PadForge.Common.ColorwayPictures.Fill("XboxSeries", menu.Choices, () => 0, view.Dispatcher, CancellationToken.None);
                    drawing.Wait(System.Threading.Tasks.Task.Run(async () =>
                    {
                        while (menu.Choices.Any(c => c.Picture == null && c.Fault == PadForge.Common.Shells.ShellFault.None)) await System.Threading.Tasks.Task.Delay(50);
                    }));
                    drawing.Step(menu.Choices.Count + " list pictures in " + clock.ElapsedMilliseconds + " ms");
                    picker.ApplyTemplate();
                    var popup = (System.Windows.Controls.Primitives.Popup)picker.Template.FindName("Popup", picker);
                    var list = (FrameworkElement)popup.Child;
                    popup.Child = null;
                    drawing.PictureControl(list, "colorway-list.png");
                    drawing.Step("the list's scroller: " + string.Join(", ", Within<ScrollViewer>(list).Select(s => s.ViewportHeight + " of " + s.ExtentHeight)));
                    foreach (var scroller in Within<ScrollViewer>(list)) scroller.ScrollToEnd();
                    drawing.PictureControl((FrameworkElement)Detached(list), "colorway-list-yours.png");

                    var flat = new ControllerModel2DView();
                    flat.Bind(pad);
                    drawing.Picture(drawing.Ground(flat), "colorway-view-2d.png", 1100 - 264, 430);

                    var fresh = new ColorwayBuilderDialog("XboxSeries", null, null) { AskLeave = () => true };
                    drawing.PictureWindow(fresh, "colorway-builder-new.png", () => drawing.Wait(fresh.ShowPreviewAsync()));

                    var painted = new ColorwayBuilderDialog("XboxSeries", null, null) { AskLeave = () => true };
                    drawing.PictureWindow(painted, "colorway-builder-picture.png", () =>
                    {
                        painted.NameBox.Text = "Two Halves";
                        painted.FrontPicture.Take(ColorwayTests.Picture(960, 600));
                        painted.FrontPicture.TurnSlider.Value = 20;
                        drawing.Wait(painted.ShowPreviewAsync());
                        painted.RowsScroll.ScrollToVerticalOffset(painted.RowsScroll.VerticalOffset + painted.FrontPicture.TranslatePoint(new Point(), painted.RowsScroll).Y);
                        painted.UpdateLayout();
                    });
                    var picking = new ColorwayBuilderDialog("DualSense", null, null) { AskLeave = () => true };
                    drawing.PictureWindow(picking, "colorway-builder-picking.png", () =>
                    {
                        picking.Draft.SetColor("shell", Color.FromRgb(0x24, 0x5C, 0x3C));
                        picking.ColorRows.Children.OfType<PadForge.Controls.SettingRow>().First()
                            .Children.OfType<StackPanel>().Single().Children.OfType<System.Windows.Controls.Primitives.ToggleButton>().Single().IsChecked = true;
                        picking.Picker.Green = 0x70;
                        drawing.Wait(picking.ShowPreviewAsync());
                    });
                    var edited = new ColorwayBuilderDialog("XboxSeries", PadForge.Common.Shells.ShellCatalog.Usable("XboxSeries", id), null, atName: false) { AskLeave = () => true };
                    drawing.PictureWindow(edited, "colorway-builder-edit.png", () => drawing.Wait(edited.ShowPreviewAsync()));
                    var plain = new ColorwayBuilderDialog("Xbox360", null, null) { AskLeave = () => true };
                    drawing.PictureWindow(plain, "colorway-builder-360.png", () =>
                    {
                        plain.RowsScroll.ScrollToEnd();
                        drawing.Wait(plain.ShowPreviewAsync());
                    });
                    var low = new ColorwayBuilderDialog("DS4", null, null) { AskLeave = () => true, MaxHeight = 540 };
                    drawing.PictureWindow(low, "colorway-builder-low.png", () => drawing.Wait(low.ShowPreviewAsync()));
                }
                finally
                {
                    PadForge.Common.Shells.UserShells.LoadRegistry(before);
                    try { Directory.Delete(folder, recursive: true); }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
                }

                static IEnumerable<T> Within<T>(DependencyObject root) where T : DependencyObject
                {
                    for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
                    {
                        var child = VisualTreeHelper.GetChild(root, i);
                        if (child is T hit) yield return hit;
                        foreach (var deeper in Within<T>(child)) yield return deeper;
                    }
                }

                // A drawn control stands in the ground it was drawn on.
                static FrameworkElement Detached(FrameworkElement control)
                {
                    ((Border)control.Parent).Child = null;
                    return control;
                }
            });
        }

        /// <summary>The About board's page: PadForge 6.0.0 up to date over the
        /// first five credits. Then what the board does not draw: the
        /// credits opened, found by a query and matching none, an update
        /// waiting, the 900 frame, where the buttons start a line of their
        /// own, and the light theme, after which the dark one comes
        /// back.</summary>
        [Fact]
        public void DrawAbout()
        {
            Run("about", drawing =>
            {
                var strings = PadForge.Resources.Strings.Strings.Instance;
                var vm = new SettingsViewModel { ApplicationVersion = "6.0.0 (r5210, 1a2b3c4)", VersionNumber = "6.0.0" };
                vm.SetUpdateStatus(() => string.Format(strings.Update_UpToDate_Format, "6.0.0"), upToDate: true);
                var page = new AboutPage { DataContext = vm };
                var ground = drawing.Ground(page);
                drawing.Step("the page is made");
                double width = 1280 - PaneAndEdge, height = 1000 - TitleBar;
                drawing.Picture(ground, "about.png", width, height);

                // The credits' card at the top of the view, with the page's
                // own space over it.
                var scroller = (ScrollViewer)page.Content;
                var list = (StackPanel)page.FindName("CreditsList");
                var card = (FrameworkElement)((FrameworkElement)list.Parent).Parent;
                var search = (PadForge.Controls.SearchField)page.FindName("CreditsSearch");
                var more = (Wpf.Ui.Controls.Button)page.FindName("ShowAllCreditsButton");
                void AtCredits()
                {
                    ground.UpdateLayout();
                    double top = card.TransformToAncestor((Visual)scroller.Content).Transform(new Point()).Y;
                    scroller.ScrollToVerticalOffset(top - 28);
                }
                drawing.Picture(ground, "about-credits-open.png", width, height, () =>
                {
                    more.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                    AtCredits();
                });
                more.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                drawing.Picture(ground, "about-credits-found.png", width, height, () =>
                {
                    search.Text = "dualshock";
                    AtCredits();
                });
                drawing.Picture(ground, "about-credits-none.png", width, height, () =>
                {
                    search.Text = "zzqx";
                    AtCredits();
                });
                search.Text = string.Empty;

                drawing.Picture(ground, "about-update-waiting.png", width, height, () =>
                {
                    scroller.ScrollToTop();
                    vm.IsUpdateAvailable = true;
                    vm.SetUpdateStatus(() => string.Format(strings.Update_Available_Format, "6.0.1"));
                });
                vm.IsUpdateAvailable = false;
                vm.SetUpdateStatus(() => string.Format(strings.Update_UpToDate_Format, "6.0.0"), upToDate: true);
                drawing.Picture(ground, "about-900.png", 900 - PaneAndEdge, height);

                try
                {
                    drawing.Picture(ground, "about-light.png", width, height, () =>
                    {
                        PageRenderDump.ApplyTheme(ApplicationTheme.Light);
                        PadForge.Common.EmberTheme.ApplyAccent();
                    });
                }
                finally
                {
                    PageRenderDump.ApplyTheme(ApplicationTheme.Dark);
                    PadForge.Common.EmberTheme.ApplyAccent();
                }
            });
        }

        /// <summary>A dialog made by a constructor the app keeps to itself:
        /// the one whose parameters take <paramref name="arguments"/>.</summary>
        private static T Make<T>(params object[] arguments) where T : Window
        {
            const System.Reflection.BindingFlags any = System.Reflection.BindingFlags.Public
                | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
            foreach (var constructor in typeof(T).GetConstructors(any))
            {
                var parameters = constructor.GetParameters();
                if (parameters.Length != arguments.Length) continue;
                bool fits = true;
                for (int i = 0; i < parameters.Length && fits; i++)
                    fits = arguments[i] == null
                        ? !parameters[i].ParameterType.IsValueType
                        : parameters[i].ParameterType.IsInstanceOfType(arguments[i]);
                if (fits) return (T)constructor.Invoke(arguments);
            }
            throw new InvalidOperationException("No constructor of " + typeof(T).Name + " takes these arguments.");
        }

        /// <summary>A removal window with one row the removal takes and one
        /// it keeps, shown the way a preview shows its rows.</summary>
        private static Window RemovalWith(Type window)
        {
            const System.Reflection.BindingFlags own = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
            var dialog = (Window)window.GetConstructors(own)[0].Invoke(new object[] { null });
            var rowType = window.GetNestedType("EntryRow");
            var rows = (System.Collections.IList)Activator.CreateInstance(typeof(System.Collections.Generic.List<>).MakeGenericType(rowType));
            foreach (var (title, location, outcome, removed, detail) in new[]
                     {
                         ("Driver package", "oem5.inf (hidmaestro.inf)", "Removed", true, (string)null),
                         ("Device node", @"ROOT\HIDMAESTRO\0000", "Removed", true, null),
                         ("Service setting", @"HKLM\SYSTEM\CurrentControlSet\Services\xinputhid", "Kept", false, "Stays: HIDMaestro never recorded its earlier value"),
                     })
            {
                object row = Activator.CreateInstance(rowType);
                rowType.GetProperty("Kind").SetValue(row, title);
                rowType.GetProperty("Title").SetValue(row, title);
                rowType.GetProperty("Location").SetValue(row, location);
                rowType.GetProperty("Outcome").SetValue(row, outcome);
                rowType.GetProperty("IsRemoved").SetValue(row, removed);
                rowType.GetProperty("Detail").SetValue(row, detail);
                rows.Add(row);
            }
            window.GetMethod("ShowEntries", own).Invoke(dialog, new object[] { rows });
            return dialog;
        }

        /// <summary>Read Your Recording (#600) as the Recorder board draws
        /// it: a recording of a pad, its Settings and Devices part shown, and
        /// again with Activity left out and Input shown. The dialog stands on
        /// the frame the window's dialog ground gives it.</summary>
        [Fact]
        public void DrawRecordingReview()
        {
            Run("review", drawing =>
            {
                using var host = new RecorderTestHost();
                var pad = RecorderTestKit.Pad("DualSense Wireless Controller");
                host.DeviceList.Add(pad);
                host.DeviceList.Add(RecorderTestKit.Pad("Xbox Series X Controller", 0x045E, 0x0B13));
                host.System.Add("Windows build 26200.7171, version 25H2, Professional, display at 150 %");
                host.Controllers.Add("C1 type=Xbox360 enabled=1 connected=1");
                host.SettingsPart.Add("assign device=D1 controller=C1");
                host.Lines.Add((System.Diagnostics.Stopwatch.GetTimestamp(), "HEARTBEAT poll=0.4% gen0=12"));
                var recorder = new ProblemRecorder(host) { FrozenClock = System.Diagnostics.Stopwatch.GetTimestamp() };
                Assert.True(recorder.Start().Ok);
                var capture = recorder.CaptureForTest;
                var state = RecorderTestKit.Rest();
                for (int i = 0; i < 300; i++)
                {
                    state.Axis[0] = 32768 + (int)(20000 * Math.Sin(i / 20.0));
                    state.Buttons[0] = i % 40 < 6;
                    capture.Input(pad, state);
                    capture.OutGamepad(0, new Gamepad { ThumbLX = (short)(20000 * Math.Sin(i / 20.0)), Buttons = (ushort)(i % 40 < 6 ? Gamepad.A : 0) });
                    capture.Advance(0.4);
                }
                string zip = recorder.Stop(wait: true).Path;
                var review = PadForge.Common.Recording.RecordingReview.Open(zip);
                var model = new PadForge.Common.Recording.RecordingReviewModel(review,
                    () => Array.Empty<(PadForge.Engine.Privacy.PrivateKind, string)>(), host.Environment());
                try
                {
                    var view = new RecordingReviewView { DataContext = model };
                    var frame = new Border { CornerRadius = new CornerRadius(12), BorderThickness = new Thickness(1), Child = view, Width = 1100 };
                    frame.SetResourceReference(Border.BackgroundProperty, "CardBackgroundFillColorDefaultBrush");
                    frame.SetResourceReference(Border.BorderBrushProperty, "SteelLineBrush");
                    var ground = drawing.Ground(new Border { Padding = new Thickness(24), Child = frame });
                    // The scrub check runs on a worker: each picture waits for
                    // its answer, so it shows the answer and never the line
                    // that says the check runs.
                    drawing.Picture(ground, "review.png", 1148, 980, () => drawing.Wait(model.Checked));
                    drawing.Picture(ground, "review-input.png", 1148, 980, () =>
                    {
                        model.Parts.Single(p => p.Info.Part == PadForge.Engine.Recording.RecordingParts.Activity).Keep = false;
                        model.Select(model.Parts.Single(p => p.Info.Part == PadForge.Engine.Recording.RecordingParts.Input));
                        drawing.Wait(model.Checked);
                    });
                }
                finally { model.Close(); }
            });
        }

        /// <summary>Each dialog on the shared frame (#574), with the data
        /// its board draws, from a window shown off every screen and never
        /// activated. A dialog that listens to a device or the network is
        /// drawn as it opens, before anything answers.</summary>
        [Fact]
        public void DrawDialogs()
        {
            Run("dialogs", drawing =>
            {
                // The Confirm board.
                drawing.PictureWindow(Make<ConfirmDialog>("Delete Rocket League?",
                    "The profile and its auto-switch rule are removed. This cannot be undone.", "Delete", null, ConfirmKind.Destructive, null),
                    "dialog-confirm-delete.png");
                drawing.PictureWindow(Make<ConfirmDialog>("Updates for Community Configs",
                    "2 of your community configs have a newer version.", "Update", "Star Courier\nDeep Rock", ConfirmKind.Primary, "Not Now"),
                    "dialog-confirm-primary.png");
                drawing.PictureWindow(Make<ConfirmDialog>("Cleanup Did Not Finish",
                    "Some old driver files are still on this PC.", null, null, ConfirmKind.Destructive, null),
                    "dialog-confirm-notice.png");
                drawing.PictureWindow(Make<KeepDriverDialog>("Corsair K70 RGB PRO", 10, false, false), "dialog-keep.png");
                drawing.PictureWindow(Make<BlissBoxPlayerDialog>(2, "Bliss-Box 4-Play, port 2"), "dialog-player-number.png");
                drawing.PictureWindow(RemovalWith(typeof(UninstallHIDMaestroDialog)), "dialog-uninstall-hidmaestro.png");
                drawing.PictureWindow(RemovalWith(typeof(UninstallBthPS3Dialog)), "dialog-uninstall-bthps3.png");

                // The SDL mapping dialog (#600 items 47 to 49), as the
                // Database board draws Paste and Find, then Guess and Add
                // Rows. The clipboard is never read here.
                var readClipboard = SdlMappingDialog.ReadClipboard;
                SdlMappingDialog.ReadClipboard = () => null;
                try
                {
                    const string t16000m = "030000004f04000002b4000000000000";
                    drawing.PictureWindow(new SdlMappingDialog(SdlMappingDialog.Mode.Paste, "T.16000M", "03001a2b4f04000002b4000000000000", new[] { "Xbox #1" },
                        t16000m + ",T.16000M Gamepad,a:b0,b:b1,x:b2,y:b3,back:b8,start:b9,leftx:a0,lefty:a1,rightx:a5,righty:a2,dpup:h0.1,dpdown:h0.4,dpleft:h0.8,dpright:h0.2,platform:Windows,"),
                        "dialog-sdl-paste.png");
                    drawing.PictureWindow(new SdlMappingDialog(SdlMappingDialog.Mode.Paste, "T.16000M", "03001a2b4f04000002b4000000000000", new[] { "Xbox #1" },
                        t16000m + ",T.16000M,a:b0,platform:Linux,"), "dialog-sdl-paste-refused.png");
                    var find = new SdlMappingDialog(SdlMappingDialog.Mode.Find, "Arcade Stick", "030000000d0f00009900000000000000", new[] { "Xbox #1" });
                    PadForge.Common.Input.SdlMappingRow FindRow(string text)
                    {
                        PadForge.Common.Input.SdlMappingRow.TryParse(text, out var row, out _);
                        return row;
                    }
                    find.SetRows(new List<PadForge.Services.SdlFindRow>
                    {
                        new(FindRow("030000000d0f00009200000000000000,HORI Fighting Stick mini 4,a:b1,b:b2,platform:Windows,"), PadForge.Common.Input.SdlMappingSource.Community, false)
                            { Detail = "The community copy built in, September 24, 2026" },
                        new(FindRow("030000000d0f00008500000000000000,HORI Fighting Commander,a:b1,b:b2,platform:Windows,"), PadForge.Common.Input.SdlMappingSource.Sdl, false)
                            { Detail = "SDL" },
                        new(FindRow("030000000d0f0000a000000000000000,HORI Fighting Stick Alpha,a:b1,b:b2,platform:Windows,"), PadForge.Common.Input.SdlMappingSource.Downloaded, false)
                            { Detail = "Downloaded November 24, 2026" },
                    });
                    drawing.PictureWindow(find, "dialog-sdl-find.png");
                    drawing.PictureWindow(new SdlMappingDialog(SdlMappingDialog.Mode.Guess, "Pedal Box", null, new[] { "Xbox #1" },
                        "8f0c1d2e000040008000000000000001,Pedal Box,a:b0,b:b1,leftx:a0,lefty:a1,lefttrigger:a2,righttrigger:a5,platform:Windows,"),
                        "dialog-sdl-guess.png");
                    drawing.PictureWindow(new SdlMappingDialog(SdlMappingDialog.Mode.AddRows, null, null, null,
                        t16000m + ",T.16000M,a:b0,b:b1,platform:Windows,\n030000000d0f00009200000000000000,Arcade Stick,a:b1,platform:Windows,\n030000000d0f00009200000000000000,Arcade Stick,a:b1,platform:Mac OS X,"),
                        "dialog-sdl-addrows.png");
                }
                finally
                {
                    SdlMappingDialog.ReadClipboard = readClipboard;
                }

                drawing.PictureWindow(new CopyFromDialog(new[]
                {
                    new CopyFromDialog.DeviceEntry { Name = "Xbox #2", Detail = "DualSense Wireless Controller" },
                    new CopyFromDialog.DeviceEntry { Name = "Keyboard + Mouse #1", Detail = "Xbox Series X Controller" },
                    new CopyFromDialog.DeviceEntry { Name = "8BitDo Pro 2", Detail = "Not assigned, keeps mappings from before" },
                }, "Replace the mappings and per-device tuning of Xbox #1 with another controller\u2019s."), "dialog-copy-from.png");
                drawing.PictureWindow(new PickSoundDialog(new[]
                {
                    new PickSoundDialog.Item("alert.wav", "Arcade Pack", "pfsound://Arcade Pack/alert.wav"),
                    new PickSoundDialog.Item("chime.wav", "Arcade Pack", "pfsound://Arcade Pack/chime.wav"),
                    new PickSoundDialog.Item("level-up.wav", "Arcade Pack", "pfsound://Arcade Pack/level-up.wav"),
                }, allowBrowse: true, previewSlot: 0, previewVolume: 100, preselectValue: "pfsound://Arcade Pack/chime.wav"),
                    "dialog-pick-sound.png");

                // The Record board.
                var edit = new ProfileDialog();
                edit.LoadForEdit("Rocket League", new[] { @"C:\Games\rocketleague\Binaries\Win64\RocketLeague.exe" });
                drawing.PictureWindow(edit, "dialog-profile-edit.png");
                var games = new ProfileDialog();
                games.LoadForEdit("Shooters", new[]
                {
                    @"C:\Games\Apex\r5apex.exe", @"C:\Games\Halo Infinite\HaloInfinite.exe",
                    @"D:\SteamLibrary\steamapps\common\Counter-Strike Global Offensive\game\bin\win64\cs2.exe",
                }, pollingOverrideHz: 500);
                drawing.PictureWindow(games, "dialog-profile-edit-games.png");
                var fresh = new ProfileDialog();
                fresh.ForNew();
                drawing.PictureWindow(fresh, "dialog-profile-new.png");

                const string pad = "7d0a2c5e-0000-0000-0000-000000000001";
                var inputs = new[]
                {
                    new InputChoice { Descriptor = "Button 4", DisplayName = "Left Bumper", DeviceGuid = pad, DeviceLabel = "Xbox Series X Controller" },
                    new InputChoice { Descriptor = "Button 5", DisplayName = "Right Bumper", DeviceGuid = pad, DeviceLabel = "Xbox Series X Controller" },
                    new InputChoice { Descriptor = "Axis 4", DisplayName = "Left Trigger", DeviceGuid = pad, DeviceLabel = "Xbox Series X Controller" },
                };
                var aim = new PadForge.Engine.Data.ShiftActivator
                {
                    LayerName = "Aim", LayerMask = "Aim", Mode = "Hold", Kind = "Button", Descriptor = "Button 4", DeviceGuid = pad,
                };
                var others = new[] { new PadForge.Engine.Data.ShiftActivator { LayerName = "Menu", LayerMask = "Menu" } };
                drawing.PictureWindow(new ShiftActivatorDialog(inputs, aim, others), "dialog-shift-layer.png");
                drawing.PictureWindow(new ShiftActivatorDialog(inputs, null, others), "dialog-shift-layer-new.png");
                var sprint = new PadForge.Engine.Data.ShiftActivator
                {
                    LayerName = "Sprint", LayerMask = "Sprint", Mode = "Toggle", Kind = "Chord", Descriptor = "Button 4", DeviceGuid = pad,
                    ChordSecondDescriptor = "Button 5", ChordSecondDeviceGuid = pad, DelayMs = 250, AutoCancelMs = 5000, Color = "#FF6B2C",
                };
                // With the Shift Layer Flyout on, More holds the Flyout row
                // (#581), and a layer whose choice is not the default opens
                // More by that alone.
                drawing.PictureWindow(new ShiftActivatorDialog(inputs, sprint, others, flyoutEnabled: true), "dialog-shift-layer-more.png");
                var brief = new PadForge.Engine.Data.ShiftActivator
                {
                    LayerName = "Aim", LayerMask = "Aim", Mode = "Hold", Kind = "Button", Descriptor = "Button 4", DeviceGuid = pad,
                    Flyout = PadForge.Engine.Data.LayerFlyout.Brief,
                };
                drawing.PictureWindow(new ShiftActivatorDialog(inputs, brief, others, flyoutEnabled: true), "dialog-shift-layer-flyout.png");
                var trigger = new PadForge.Engine.Data.ShiftActivator
                {
                    LayerName = "Scope", LayerMask = "Scope", Mode = "Hold", Kind = "Axis", Descriptor = "Axis 4", DeviceGuid = pad, AxisThreshold = 0.6,
                };
                drawing.PictureWindow(new ShiftActivatorDialog(inputs, trigger, others), "dialog-shift-layer-axis.png");
                var ring = new PadForge.Engine.Data.ShiftActivator
                {
                    LayerName = "Weapons", LayerMask = "Weapons", Mode = "Cycle", Kind = "Button", Descriptor = "Button 5", DeviceGuid = pad,
                    CyclePrevDescriptor = "Button 4", CyclePrevDeviceGuid = pad, CycleLayers = "Menu|Weapons",
                };
                drawing.PictureWindow(new ShiftActivatorDialog(inputs, ring, others), "dialog-shift-layer-cycle.png");
                drawing.PictureWindow(new ShiftActivatorDialog("Base", "#7CC7EA", ""), "dialog-shift-layer-base.png");
                drawing.PictureWindow(new ShiftActivatorDialog("Base", "#7CC7EA", "", "", flyoutEnabled: true), "dialog-shift-layer-base-flyout.png");

                // The four dialogs that list what a registry holds. Each
                // registry takes the board's rows for its pictures and gets
                // its own back after.
                var tags = PadForge.Common.Input.NfcTagRegistry.SaveRegistry();
                try
                {
                    PadForge.Common.Input.NfcTagRegistry.LoadRegistry(new[] { ("04A2B91C7F6180", "Mario", 1), ("04D7715A3C2B80", "Link", 2) });
                    drawing.PictureWindow(new RegisterNfcTagDialog(), "dialog-nfc-tags.png");
                    // A tag read while the dialog is open.
                    drawing.PictureWindow(new RegisterNfcTagDialog(), "dialog-nfc-tags-read.png",
                        () => PadForge.Common.Input.NfcTagRegistry.RaiseControllerTag("04F31B2A9C4D80"));
                    PadForge.Common.Input.NfcTagRegistry.LoadRegistry(Array.Empty<(string, string, int)>());
                    drawing.PictureWindow(new RegisterNfcTagDialog(), "dialog-nfc-tags-none.png");
                }
                finally { PadForge.Common.Input.NfcTagRegistry.LoadRegistry(tags); }

                var phrases = PadForge.Common.Input.VoicePhraseRegistry.SaveRegistry();
                bool listening = VoiceMacroService.Enabled;
                try
                {
                    PadForge.Common.Input.VoicePhraseRegistry.LoadRegistry(new[] { ("reload", "Reload", 1), ("open map", "Map", 2) });
                    VoiceMacroService.Enabled = true;
                    var heard = new RegisterVoicePhraseDialog();
                    drawing.PictureWindow(heard, "dialog-voice-macros.png",
                        () => heard.ShowHeard("Headset Microphone", "reload", 0.93f, fired: true));
                    var ignored = new RegisterVoicePhraseDialog();
                    drawing.PictureWindow(ignored, "dialog-voice-macros-ignored.png",
                        () => ignored.ShowHeard("Headset Microphone", "open map", 0.41f, fired: false));
                    VoiceMacroService.Enabled = false;
                    drawing.PictureWindow(new RegisterVoicePhraseDialog(), "dialog-voice-macros-off.png");
                }
                finally
                {
                    VoiceMacroService.Enabled = listening;
                    PadForge.Common.Input.VoicePhraseRegistry.LoadRegistry(phrases);
                }

                var words = PadForge.Common.Input.Twitch.ChatCommandRegistry.SaveRegistry();
                try
                {
                    PadForge.Common.Input.Twitch.ChatCommandRegistry.LoadRegistry(new[] { ("a", 1), ("b", 2), ("up", 3) });
                    drawing.PictureWindow(new ChatCommandsDialog(), "dialog-chat-commands.png");
                }
                finally { PadForge.Common.Input.Twitch.ChatCommandRegistry.LoadRegistry(words); }

                var learned = PadForge.Common.Input.HandheldButtonRegistry.SaveRegistry();
                string machine = PadForge.Common.Input.HandheldButtonRegistry.MachineKey;
                try
                {
                    PadForge.Common.Input.HandheldButtonRegistry.LoadRegistry(new[]
                    {
                        new PadForge.Common.Input.HandheldButtonRegistry.Entry { Name = "Armoury Crate", Button = 0, Keys = new[] { 0x7C } },
                        new PadForge.Common.Input.HandheldButtonRegistry.Entry { Name = "Command Center", Button = 1, Keys = new[] { 0x7D } },
                    }, machine);
                    drawing.PictureWindow(new LearnHandheldButtonDialog(), "dialog-hidden-buttons.png");
                    PadForge.Common.Input.HandheldButtonRegistry.LoadRegistry(
                        Array.Empty<PadForge.Common.Input.HandheldButtonRegistry.Entry>(), machine);
                    drawing.PictureWindow(new LearnHandheldButtonDialog(), "dialog-hidden-buttons-none.png");
                }
                finally { PadForge.Common.Input.HandheldButtonRegistry.LoadRegistry(learned, machine); }

                // Import Profile, of the Dialogs board.
                drawing.PictureWindow(new ImportConfigDialog(@"C:\Profiles\Star Courier.rewasd", ImportProfileDialogTests.StarCourier()),
                    "dialog-import-profile.png");

                // The Links board.
                const System.Reflection.BindingFlags own = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
                var say = typeof(PairDeviceDialog).GetMethod("SetStatus", own);
                var pairing = new PairDeviceDialog(new SettingsViewModel());
                drawing.PictureWindow(pairing, "dialog-pair-wii.png");
                var searching = new PairDeviceDialog(new SettingsViewModel());
                drawing.PictureWindow(searching, "dialog-pair-wii-searching.png", () =>
                {
                    typeof(PairDeviceDialog).GetMethod("ShowWorking", own).Invoke(searching, new object[] { true });
                    say.Invoke(searching, new object[] { PadForge.Resources.Strings.Strings.Instance.WiiPair_Searching, true, false, false });
                });
                var failed = new PairDeviceDialog(new SettingsViewModel());
                drawing.PictureWindow(failed, "dialog-pair-ds3-failed.png", () =>
                {
                    ((ComboBox)failed.FindName("FamilyCombo")).SelectedIndex = 1;
                    say.Invoke(failed, new object[] { PadForge.Resources.Strings.Strings.Instance.Ds3Pair_Working, true, false, false });
                    say.Invoke(failed, new object[] { PadForge.Resources.Strings.Strings.Instance.Ds3Pair_Failed, false, false, true });
                });
                var move = new PairDeviceDialog(new SettingsViewModel());
                drawing.PictureWindow(move, "dialog-pair-move.png", () => ((ComboBox)move.FindName("FamilyCombo")).SelectedIndex = 2);
                var serialSettings = new SettingsViewModel();
                serialSettings.SerialControllers.Add(new PadForge.Common.Input.SerialControllerEntry { Port = @"FTDIBUS\VID_0403+PID_6001+A\0000", PortName = "COM3", Protocol = "stinger" });
                var serial = new PairDeviceDialog(serialSettings);
                drawing.PictureWindow(serial, "dialog-pair-serial.png", () =>
                {
                    ((ComboBox)serial.FindName("FamilyCombo")).SelectedIndex = 3;
                    say.Invoke(serial, new object[] { string.Format(PadForge.Resources.Strings.Strings.Instance.SerialPair_AddedFormat, "Stinger", "COM3"), false, true, false });
                });
                var djiSettings = new SettingsViewModel();
                djiSettings.DjiRemoteHosts.Add("192.168.7.251:40007");
                var dji = new PairDeviceDialog(djiSettings);
                drawing.PictureWindow(dji, "dialog-pair-dji.png", () => ((ComboBox)dji.FindName("FamilyCombo")).SelectedIndex = 4);

                drawing.PictureWindow(new TouchpadGestureRecorderDialog(), "dialog-gesture.png");
                var stroke = new TouchpadGestureRecorderDialog();
                drawing.PictureWindow(stroke, "dialog-gesture-drawing.png", () =>
                {
                    // The board's check mark, drawn as a finger on the surface would.
                    var begin = typeof(TouchpadGestureRecorderDialog).GetMethod("BeginFinger", own, null, new[] { typeof(int), typeof(Point) }, null);
                    var go = typeof(TouchpadGestureRecorderDialog).GetMethod("ContinueFinger", own, null, new[] { typeof(int), typeof(Point) }, null);
                    begin.Invoke(stroke, new object[] { 1, new Point(120, 110) });
                    go.Invoke(stroke, new object[] { 1, new Point(190, 170) });
                    go.Invoke(stroke, new object[] { 1, new Point(380, 40) });
                    ((TextBox)stroke.FindName("NameBox")).Text = "Check";
                });

                drawing.PictureWindow(new RemoteLinkPairDialog("482915", "A1B2C3D4E5F6071829304A5B6C7D8E9F"), "dialog-remote-pair.png");
                drawing.PictureWindow(new RemoteLinkPasswordDialog(true, PadForge.Resources.Strings.Strings.Instance.RemoteLink_PasswordSetPrompt), "dialog-remote-password-set.png");
                var mismatch = new RemoteLinkPasswordDialog(true, PadForge.Resources.Strings.Strings.Instance.RemoteLink_PasswordSetPrompt);
                drawing.PictureWindow(mismatch, "dialog-remote-password-mismatch.png", () =>
                {
                    ((PasswordBox)mismatch.FindName("PwBox")).Password = "one";
                    ((PasswordBox)mismatch.FindName("ConfirmBox")).Password = "two";
                    ((System.Windows.Controls.Primitives.ButtonBase)mismatch.FindName("OkButton")).RaiseEvent(
                        new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                });
                drawing.PictureWindow(new RemoteLinkPasswordDialog(false, PadForge.Resources.Strings.Strings.Instance.RemoteLink_PasswordUnlockPrompt), "dialog-remote-password-unlock.png");

                PadForge.Engine.RemoteLink.LinkAssignmentRequest asked = null;
                var channel = new PadForge.Engine.RemoteLink.LinkAssignmentChannel("peer", () => true, () => true, _ => null,
                    bytes =>
                    {
                        if (PadForge.Engine.RemoteLink.LinkAssignmentCodec.TryDecode(bytes, out var request, out _)) asked = request;
                        return true;
                    }, null);
                try
                {
                    var shared = new[]
                    {
                        new PadForge.Engine.RemoteLink.RemotePeerDeviceInfo { PeerLocalDeviceId = "pad-1", Name = "DualSense Wireless Controller" },
                        new PadForge.Engine.RemoteLink.RemotePeerDeviceInfo { PeerLocalDeviceId = "pad-2", Name = "Xbox Series X GIP Controller" },
                    };
                    var assignments = new RemoteAssignmentsDialog("Living Room PC", channel, () => shared);
                    drawing.PictureWindow(assignments, "dialog-remote-assignments.png", () =>
                    {
                        if (asked == null) return;
                        channel.Receive(PadForge.Engine.RemoteLink.LinkAssignmentCodec.Encode(new PadForge.Engine.RemoteLink.LinkAssignmentReply(
                            asked.RequestId, asked.DeviceId, PadForge.Engine.RemoteLink.LinkAssignmentStatus.Ok, 7, "Default",
                            new[]
                            {
                                new PadForge.Engine.RemoteLink.LinkAssignmentSlot(0, "Xbox #1", true, true),
                                new PadForge.Engine.RemoteLink.LinkAssignmentSlot(1, "Xbox #2", false, true),
                            })));
                    });
                    drawing.PictureWindow(new RemoteAssignmentsDialog("Living Room PC", channel,
                        () => Array.Empty<PadForge.Engine.RemoteLink.RemotePeerDeviceInfo>()), "dialog-remote-assignments-none.png");
                }
                finally { channel.Close(); }

                var presets = new ManageProfilesDialog(new SettingsService(new MainViewModel()));
                drawing.PictureWindow(presets, "dialog-presets.png", () =>
                {
                    ((ListBox)presets.FindName("ImportedList")).ItemsSource = new[]
                    {
                        new ManageProfilesDialog.ImportedProfileRow { Id = "user-8bitdo-pro-2", Name = "8BitDo Pro 2" },
                        new ManageProfilesDialog.ImportedProfileRow { Id = "user-flight-stick", Name = "Flight Stick", Problem = "This profile has no HID descriptor, so no controller can be made from it." },
                    };
                    ((FrameworkElement)presets.FindName("ImportedBlock")).Visibility = Visibility.Visible;
                });
                drawing.PictureWindow(new ManageProfilesDialog(new SettingsService(new MainViewModel())), "dialog-presets-none.png");
            });
        }

        /// <summary>The board's two formats: a binary one with its Speed and
        /// Throttle fields, and a JSON one that needs a key.</summary>
        internal static System.Collections.Generic.List<PadForge.Common.Input.Telemetry.CustomTelemetryFormat> BoardFormats()
        {
            var rig = new PadForge.Common.Input.Telemetry.CustomTelemetryFormat { Name = "Rig Telemetry", Length = 232 };
            rig.Fields.Add(new PadForge.Common.Input.Telemetry.CustomTelemetryField
            {
                Target = PadForge.Common.Input.Telemetry.CustomTelemetryTarget.Speed,
                Offset = 0, Type = PadForge.Common.Input.Telemetry.CustomTelemetryType.F32, Scale = 3.6, Min = 0, Max = 300,
            });
            rig.Fields.Add(new PadForge.Common.Input.Telemetry.CustomTelemetryField
            {
                Target = PadForge.Common.Input.Telemetry.CustomTelemetryTarget.Throttle,
                Offset = 4, Type = PadForge.Common.Input.Telemetry.CustomTelemetryType.F32, Scale = 1, Min = 0, Max = 1,
            });
            rig.Fields.Add(new PadForge.Common.Input.Telemetry.CustomTelemetryField
            {
                Target = PadForge.Common.Input.Telemetry.CustomTelemetryTarget.Variable, Name = "Boost",
                Offset = 8, Type = PadForge.Common.Input.Telemetry.CustomTelemetryType.U16, Scale = 0.01, Min = 0, Max = 2.5,
            });
            var dash = new PadForge.Common.Input.Telemetry.CustomTelemetryFormat
            {
                Name = "Sim Dashboard", Kind = PadForge.Common.Input.Telemetry.CustomTelemetryKind.Json, Key = "telemetry",
            };
            dash.Fields.Add(new PadForge.Common.Input.Telemetry.CustomTelemetryField
            {
                Target = PadForge.Common.Input.Telemetry.CustomTelemetryTarget.Rpm, Key = "engine.rpm", Scale = 1, Min = 0, Max = 1,
            });
            dash.Fields.Add(new PadForge.Common.Input.Telemetry.CustomTelemetryField
            {
                Target = PadForge.Common.Input.Telemetry.CustomTelemetryTarget.Handbrake, Key = "inputs.handbrake", Scale = 1, Min = 0, Max = 1,
            });
            return new System.Collections.Generic.List<PadForge.Common.Input.Telemetry.CustomTelemetryFormat> { rig, dash };
        }

        /// <summary>A picture file of one color, for a dialog that shows a
        /// chosen picture.</summary>
        private static string PictureFile(string dir, string name, int width, int height, byte red, byte green, byte blue)
        {
            var pixels = new byte[width * height * 4];
            for (int i = 0; i < pixels.Length; i += 4)
            {
                // A diagonal band, so a pan and a zoom show in the preview.
                bool band = (i / 4 % width + i / 4 / width) / 40 % 2 == 0;
                pixels[i] = band ? blue : (byte)(blue / 3);
                pixels[i + 1] = band ? green : (byte)(green / 3);
                pixels[i + 2] = band ? red : (byte)(red / 3);
                pixels[i + 3] = 255;
            }
            var bitmap = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, pixels, width * 4);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            string path = Path.Combine(dir, name);
            using (var file = File.Create(path)) encoder.Save(file);
            return path;
        }

        /// <summary>A square of one color, as an icon package's picture.</summary>
        private static ImageSource Swatch(byte red, byte green, byte blue)
        {
            var pixels = new byte[16 * 16 * 4];
            for (int i = 0; i < pixels.Length; i += 4)
            {
                pixels[i] = blue;
                pixels[i + 1] = green;
                pixels[i + 2] = red;
                pixels[i + 3] = 255;
            }
            var bitmap = BitmapSource.Create(16, 16, 96, 96, PixelFormats.Bgra32, null, pixels, 16 * 4);
            bitmap.Freeze();
            return bitmap;
        }

        /// <summary>The dialogs of the Dialogs-Large and Dialogs-Screens
        /// boards (#574): Custom Formats, the keyboard screen and Screen
        /// Overlay dialog, Dreamcast Screen, Map Key Lights and the icon
        /// picker, each in its states.</summary>
        [Fact]
        public void DrawScreenDialogs()
        {
            Run("screen dialogs", drawing =>
            {
                const System.Reflection.BindingFlags own = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;

                // Custom Formats, of the Dialogs-Large board.
                drawing.PictureWindow(new CustomTelemetryFormatsDialog(BoardFormats()), "dialog-custom-formats.png");
                var json = new CustomTelemetryFormatsDialog(BoardFormats());
                drawing.PictureWindow(json, "dialog-custom-formats-json.png", () => ((ListBox)json.FindName("FormatList")).SelectedIndex = 1);
                var gears = BoardFormats();
                gears[0].UseGearValues = true;
                gears[0].GearReverse = 0;
                gears[0].GearNeutral = 11;
                gears[0].BigEndian = true;
                drawing.PictureWindow(new CustomTelemetryFormatsDialog(gears), "dialog-custom-formats-more.png");
                var twice = BoardFormats();
                twice[1].Name = twice[0].Name;
                var problem = new CustomTelemetryFormatsDialog(twice);
                drawing.PictureWindow(problem, "dialog-custom-formats-problem.png", () =>
                    typeof(CustomTelemetryFormatsDialog).GetMethod("SaveButton_Click", own)
                        .Invoke(problem, new[] { problem.FindName("SaveButton"), new RoutedEventArgs() }));
                drawing.PictureWindow(new CustomTelemetryFormatsDialog(null), "dialog-custom-formats-none.png");

                // The keyboard screen and Screen Overlay dialog, of the
                // Dialogs-Screens board.
                var screens = new KeyboardScreenService(new SettingsViewModel(), null);
                var overlay = PadForge.Common.Input.KeyboardScreens.KeyboardScreenInfo.Overlay(1);
                object window = (Size?)new Size(320, 240);
                KeyboardScreenDialog Screen(PadForge.Common.Input.KeyboardScreens.KeyboardScreenInfo screen, KeyboardScreenData data, string profile = "Rocket League")
                    => Make<KeyboardScreenDialog>(screens, screen, data, profile, null, window);
                drawing.PictureWindow(Screen(overlay, new KeyboardScreenData { Mode = KeyboardScreenMode.Clock }), "dialog-screen-overlay-clock.png");
                drawing.PictureWindow(Screen(overlay, new KeyboardScreenData { Mode = KeyboardScreenMode.Lightbar }), "dialog-screen-overlay-lightbar.png");
                drawing.PictureWindow(Screen(overlay, new KeyboardScreenData { Mode = KeyboardScreenMode.ProfileName }), "dialog-screen-overlay-profile-name.png");
                drawing.PictureWindow(Screen(overlay, new KeyboardScreenData { Mode = KeyboardScreenMode.ProfilePicture },
                    "A Profile with a Name That Runs Well Past the Width of Its Button"), "dialog-screen-overlay-profile-picture.png");
                string picture = PictureFile(drawing.Folder, "chosen-picture.png", 400, 400, 0xFF, 0x6B, 0x2C);
                drawing.PictureWindow(Screen(overlay, new KeyboardScreenData { Mode = KeyboardScreenMode.Picture, Picture = picture, Zoom = 400, PanX = 120, PanY = 60 }),
                    "dialog-screen-overlay-picture.png");
                drawing.PictureWindow(Screen(new PadForge.Common.Input.KeyboardScreens.KeyboardScreenInfo("dump-mono",
                        PadForge.Common.Input.KeyboardScreens.KeyboardScreenKind.Monochrome, "G15", "G15"),
                    new KeyboardScreenData { Mode = KeyboardScreenMode.ProfileName }), "dialog-keyboard-screen-mono.png");
                drawing.PictureWindow(Screen(new PadForge.Common.Input.KeyboardScreens.KeyboardScreenInfo("dump-color",
                        PadForge.Common.Input.KeyboardScreens.KeyboardScreenKind.Color, "G19", "G19"),
                    new KeyboardScreenData { Mode = KeyboardScreenMode.Clock }), "dialog-keyboard-screen-color.png");
                drawing.PictureWindow(Screen(new PadForge.Common.Input.KeyboardScreens.KeyboardScreenInfo("dump-color",
                        PadForge.Common.Input.KeyboardScreens.KeyboardScreenKind.Color, "G19", "G19"),
                    new KeyboardScreenData { Mode = KeyboardScreenMode.Picture, Picture = picture }), "dialog-keyboard-screen-color-picture.png");

                // Dreamcast Screen.
                var vmu = new DreamcastScreenService(new SettingsViewModel(), null);
                using (var port = new PadForge.Common.Input.BlissBoxPort(@"\\?\hid#padforge-dump", 0x0D04, Guid.NewGuid(), 1))
                {
                    drawing.PictureWindow(Make<DreamcastScreenDialog>(vmu, port, new BlissBoxPortData { ScreenMode = DreamcastScreenMode.ProfileName }, "Rocket League", null),
                        "dialog-dreamcast.png");
                    drawing.PictureWindow(Make<DreamcastScreenDialog>(vmu, port, new BlissBoxPortData { ScreenMode = DreamcastScreenMode.Picture }, "Rocket League", null),
                        "dialog-dreamcast-picture.png");
                    drawing.PictureWindow(Make<DreamcastScreenDialog>(vmu, port, new BlissBoxPortData { ScreenMode = DreamcastScreenMode.ProfilePicture },
                        "A Profile with a Name That Runs Well Past the Width of Its Button", null), "dialog-dreamcast-profile-picture.png");
                }

                // Map Key Lights: a board with most of its keys named, idle and
                // then with a light lit.
                var lights = new PadForge.Common.Input.Peripherals.OutputPath(PadForge.Common.Input.Peripherals.OutputFamily.HidLightingUnit, "dialog-render-dump");
                PadForge.Common.Input.Peripherals.PeripheralLightMaps.ResetForTest();
                try
                {
                    var keys = new System.Collections.Generic.List<PadForge.Common.Input.Peripherals.LightInfo>();
                    // Letters, digits, Enter, Escape, Backspace, Tab, Space and the keys beside them.
                    for (int usage = 0x04; usage <= 0x38; usage++)
                        keys.Add(new PadForge.Common.Input.Peripherals.LightInfo(keys.Count, PadForge.Common.Input.Peripherals.LightKind.Key,
                            (ushort)usage, PadForge.Common.Input.Peripherals.LightKeySource.Device));
                    for (int unnamed = 0; unnamed < 6; unnamed++)
                        keys.Add(new PadForge.Common.Input.Peripherals.LightInfo(keys.Count, PadForge.Common.Input.Peripherals.LightKind.Key,
                            0, PadForge.Common.Input.Peripherals.LightKeySource.None));
                    PadForge.Common.Input.Peripherals.PeripheralLightMaps.Publish(lights,
                        new PadForge.Common.Input.Peripherals.LightMap(keys.ToArray()) { Product = "dump:keyboard" });
                    drawing.PictureWindow(new MapKeyLightsDialog(lights, "Corsair K70 RGB PRO"), "dialog-map-key-lights.png");
                    var listening = new MapKeyLightsDialog(lights, "Corsair K70 RGB PRO");
                    drawing.PictureWindow(listening, "dialog-map-key-lights-listening.png", () =>
                        ((MapKeyLightsViewModel)typeof(MapKeyLightsDialog).GetField("_vm", own).GetValue(listening)).Start());
                }
                finally
                {
                    PadForge.Common.Input.Peripherals.PeripheralLightMaps.ResetForTest();
                }

                // The icon picker: its Emoji tab as a menu cell opens it, the
                // same with an emoji held, and its Images tab with a package
                // of pictures, the second one held.
                var emoji = new IconPicker();
                emoji.Prepare("", PadForge.Resources.Strings.Strings.Instance.Menu_Icon_None);
                drawing.PictureControl(emoji, "icon-picker-emoji.png");
                var held = new IconPicker();
                held.Prepare("🚀", PadForge.Resources.Strings.Strings.Instance.Pad_Shift_Icon_Reset);
                drawing.PictureControl(held, "icon-picker-emoji-held.png");
                var none = new IconPicker();
                none.Prepare("", PadForge.Resources.Strings.Strings.Instance.Menu_Icon_None);
                typeof(IconPicker).GetMethod("SetTab", own).Invoke(none, new object[] { true });
                drawing.PictureControl(none, "icon-picker-images-none.png");
                var images = new IconPicker();
                images.Prepare("", PadForge.Resources.Strings.Strings.Instance.Menu_Icon_None);
                var pictures = new System.Collections.Generic.List<IconPicker.IconChoice>();
                for (int i = 0; i < 12; i++)
                    pictures.Add(new IconPicker.IconChoice("pficon://Racing Pack/" + i + ".png", "Picture " + (i + 1),
                        Swatch((byte)(60 + i * 16), (byte)(200 - i * 12), (byte)(90 + i * 13)), i == 1));
                var more = new System.Collections.Generic.List<IconPicker.IconChoice>();
                for (int i = 0; i < 40; i++)
                    more.Add(new IconPicker.IconChoice("pficon://Flight Deck/" + i + ".png", "Picture " + (i + 1),
                        Swatch((byte)(220 - i * 4), (byte)(120 + i * 3), (byte)(40 + i * 5)), false));
                ((ItemsControl)images.FindName("PackageGroups")).ItemsSource = new System.Collections.Generic.List<IconPicker.IconGroup>
                {
                    new IconPicker.IconGroup("Racing Pack", pictures),
                    new IconPicker.IconGroup("Flight Deck", more),
                };
                ((UIElement)images.FindName("NoPackagesText")).Visibility = Visibility.Collapsed;
                typeof(IconPicker).GetMethod("SetTab", own).Invoke(images, new object[] { true });
                drawing.PictureControl(images, "icon-picker-images.png");
            });
        }

        /// <summary>The Wheel group's two cards (#588) alone in the Rumble and
        /// Haptics section, at the width its board draws them, in the states
        /// the Centering board has: Vehicle mode with the mark on the curve,
        /// the same with More open, Spring mode, a wheel routed through SDL
        /// (no Wheel card, the Wheel Range row, no torque set, so the line
        /// that says so), and a wheel that gives less than the car asks. Then
        /// the Release Test window as it opens, with a test under way and with
        /// one done, each from a simulated wheel stepped through the test the
        /// engine runs.</summary>
        [Fact]
        public void DrawCentering()
        {
            Run("centering", drawing =>
            {
                const double CardWidth = 692.67 + 72;
                var native = new PadForge.Common.Input.WheelCenteringFacts(true, true, true, 0,
                    PadForge.Engine.Steering.CenteringEffects.All, PadForge.Engine.Steering.WheelCalibration.FourBitDamperSteps);
                var generic = new PadForge.Common.Input.WheelCenteringFacts(false, true, true, 0,
                    PadForge.Engine.Steering.CenteringEffects.Spring | PadForge.Engine.Steering.CenteringEffects.Damper,
                    PadForge.Engine.Steering.WheelCalibration.FineDamperSteps);
                // The board's own wheel: a sedan on a wheel of 5 N·m, standing 10 degrees off center,
                // with a game sending 60 mph.
                const double SixtyMph = 60 * 0.44704;
                PadForge.Engine.Data.PadSetting Board() => new() { CenteringMode = "1", CenteringWheelTorque = "50" };

                var vm = new PadViewModel(0);
                var page = new PadPage { DataContext = vm };
                page.BindSteamVrState(new SettingsViewModel { IsSteamVrInstalled = true });
                var ground = drawing.Ground(page);
                vm.SelectedConfigTab = PadViewModel.WheelTabIndex;
                UIElement Part(string name) => (UIElement)page.FindName(name);
                // A live frame: the game's speed first, which moves the curve, then the mark on that curve.
                void Mark(double degrees)
                {
                    var frame = new PadForge.Engine.Steering.CenteringFrame { AngleDegrees = degrees, Speed = SixtyMph, Grip = 1.0 };
                    vm.UpdateCenteringLive(new PadForge.Engine.Steering.CenteringLive(true, frame, true, false));
                    var curve = vm.CenteringPreview.Curve;
                    frame.TorqueNm = Math.Sign(degrees) * Math.Min(curve.Torque(Math.Abs(degrees) * Math.PI / 180.0), vm.CenteringPreview.WheelTorque);
                    vm.UpdateCenteringLive(new PadForge.Engine.Steering.CenteringLive(true, frame, true, false));
                }

                drawing.Picture(ground, "centering-vehicle.png", CardWidth, 900, () =>
                {
                    foreach (string name in new[] { "TabForceFeedback", "TabImpulseTriggers", "TabAdaptiveTriggers", "TabBassShakers" })
                        Part(name).Visibility = Visibility.Collapsed;
                    Part("TabWheel").Visibility = Visibility.Visible;
                    Part("WheelCard").Visibility = Visibility.Visible;
                    vm.LoadCentering(Board(), native);
                    Mark(10);
                });
                var more = (Expander)page.FindName("CenteringMore");
                drawing.Picture(ground, "centering-vehicle-more.png", CardWidth, 1500, () => more.IsExpanded = true);
                more.IsExpanded = false;
                // The foot's row with the lift it takes under the pointer, to see the lift against the card's corners.
                var foot = (Button)page.FindName("CenteringReleaseTestButton");
                drawing.Picture(ground, "centering-foot-lift.png", CardWidth, 1150,
                    () => foot.SetResourceReference(Control.BackgroundProperty, "SteelCardHoverBrush"));
                foot.ClearValue(Control.BackgroundProperty);
                // Two cards to a row is 600 wide at the least, the narrowest the card is drawn.
                drawing.Picture(ground, "centering-vehicle-narrow.png", 600 + 72, 900);
                // The paper's own test car, which the board's chart was computed for.
                drawing.Picture(ground, "centering-x1.png", CardWidth, 900, () =>
                {
                    vm.CenteringVehicle = PadForge.Engine.Steering.SteeringVehicle.StanfordX1.Id;
                    Mark(10);
                });
                vm.CenteringVehicle = PadForge.Engine.Steering.SteeringVehicle.Sedan.Id;
                drawing.Picture(ground, "centering-over-limit.png", CardWidth, 900, () =>
                {
                    vm.CenteringWheelTorqueNm = 2.3;
                    Mark(-25);
                });
                drawing.Picture(ground, "centering-spring.png", CardWidth, 500, () =>
                {
                    vm.UpdateCenteringLive(default);
                    vm.LoadCentering(new PadForge.Engine.Data.PadSetting(), native);
                    vm.WheelAutoCenter = 40;
                });
                drawing.Picture(ground, "centering-generic.png", CardWidth, 900, () =>
                {
                    Part("WheelCard").Visibility = Visibility.Collapsed;
                    var ps = Board();
                    ps.CenteringSpeedSource = "1";
                    ps.CenteringWheelTorque = "0";
                    ps.CenteringWheelRange = "540";
                    vm.LoadCentering(ps, generic);
                    vm.UpdateCenteringLive(default);
                });

                // The window, on a simulated wheel of 2.2 N·m stepped a millisecond at a time.
                var deviceVm = new PadViewModel(0);
                deviceVm.LoadCentering(new PadForge.Engine.Data.PadSetting { CenteringMode = "1", CenteringSpeedSource = "1", CenteringFixedSpeed = "97" },
                    new PadForge.Common.Input.WheelCenteringFacts(true, true, true, 2.2, PadForge.Engine.Steering.CenteringEffects.All,
                        PadForge.Engine.Steering.WheelCalibration.FourBitDamperSteps));
                var settings = deviceVm.CenteringSettingsNow();
                PadForge.Engine.Data.UserDevice Wheel(int stopAtMs)
                {
                    var device = new PadForge.Engine.Data.UserDevice { VendorId = 0x046D, ProdId = 0xC24F, CapType = InputDeviceType.Driving };
                    var plant = new PadForge.Engine.Steering.WheelPlant();
                    long start = PadForge.Engine.Steering.WheelCenteringRuntime.NowMs();
                    device.Centering.Step(settings, string.Empty, 0, -1, 0, start, out _);
                    if (stopAtMs < 0) return device;
                    // The search for the return ratio runs in place, so the simulated clock waits for it.
                    device.Centering.TestSchedule = work => work();
                    Assert.True(device.Centering.StartTest(settings, string.Empty, start));
                    for (int ms = 1; ms < stopAtMs; ms++)
                    {
                        double axis = Math.Round(plant.Axis * 32767.0) / 32767.0;
                        var frame = device.Centering.Step(settings, string.Empty, axis, -1, 0, start + ms, out bool testing);
                        if (!testing) break;
                        plant.Command(frame);
                        plant.Advance(0.001);
                    }
                    return device;
                }
                drawing.PictureWindow(new ReleaseTestDialog(Wheel(-1), deviceVm), "dialog-release-test-ready.png");
                // Far enough in for the first release to be on the chart.
                var running = new ReleaseTestDialog(Wheel(15000), deviceVm);
                drawing.PictureWindow(running, "dialog-release-test-running.png", () => { running.ShowRunning(); running.Poll(); });
                var done = new ReleaseTestDialog(Wheel(60000), deviceVm);
                drawing.PictureWindow(done, "dialog-release-test-done.png", () => done.Poll());
            });
        }

        /// <summary>The mappings list as its boards draw it (keep16): the head
        /// with a column for each device, rows that show what a cell can hold,
        /// and each kind of open row. A controller driven by a DualSense, a
        /// keyboard and an Xbox pad that is not connected, then the picture's
        /// view with a control picked, a narrow window, and a controller with
        /// more devices than the list has columns for.</summary>
        [Fact]
        public void DrawMappingsList()
        {
            Run("list", drawing =>
            {
                const double Board = 1720 - 264, Narrow = 1100 - 264;
                double height = 1040 - 52;
                var ds = Guid.Parse("11111111-1111-1111-1111-111111111111");
                var kb = Guid.Parse("22222222-2222-2222-2222-222222222222");
                var xb = Guid.Parse("33333333-3333-3333-3333-333333333333");
                string Id(Guid g) => g.ToString("D");

                var vm = new PadViewModel(0);
                PadViewModel.MappedDeviceInfo Device(Guid id, string name, string type, int cap, bool online)
                    => new PadViewModel.MappedDeviceInfo
                    {
                        InstanceGuid = id, Name = name, TypeKey = type, IsOnline = online,
                        TypeGlyph = PadForge.Common.DeviceTypeGlyph.For(cap),
                        TypeShape = PadForge.Common.DeviceTypeGlyph.ShapeFor(cap),
                    };
                vm.MappedDevices.Add(Device(ds, "DualSense Wireless Controller", "Gamepad", InputDeviceType.Gamepad, true));
                vm.MappedDevices.Add(Device(kb, "Keyboard", "Keyboard", InputDeviceType.Keyboard, true));
                vm.MappedDevices.Add(Device(xb, "Xbox Series X Controller", "Gamepad", InputDeviceType.Gamepad, false));

                // The inputs the pickers offer, so each one names its choice.
                void Offer(Guid device, string label, params (string Descriptor, string Name)[] inputs)
                {
                    foreach (var (descriptor, name) in inputs)
                        vm.SlotAvailableInputs.Add(new InputChoice
                        {
                            Descriptor = descriptor, DisplayName = name, DeviceGuid = Id(device), DeviceLabel = label,
                        });
                }
                var padInputs = new[]
                {
                    ("Button 0", "A"), ("Button 1", "B"), ("Button 2", "X"), ("Button 3", "Y"), ("Button 9", "Left Shoulder"),
                    ("Axis 0", "Left Stick X"), ("Axis 1", "Left Stick Y"), ("Axis 2", "Left Trigger"),
                    ("Axis 3", "Right Stick X"), ("Axis 4", "Right Stick Y"), ("Axis 5", "Right Trigger"),
                };
                Offer(ds, "DualSense Wireless Controller", padInputs);
                Offer(xb, "Xbox Series X Controller", padInputs);
                Offer(kb, "Keyboard", ("Button 32", "Space"), ("Button 87", "W"), ("Button 83", "S"), ("Button 68", "D"),
                    ("Button 65", "A"), ("Button 69", "E"));
                foreach (var choice in vm.SlotAvailableInputs) vm.SlotKeyInputs.Add(choice);
                foreach (var row in vm.Mappings)
                {
                    row.UseSharedAvailableInputs(vm.SlotAvailableInputs);
                    row.UseSharedKeyInputs(vm.SlotKeyInputs);
                }

                MappingItem Row(string target) => vm.Mappings.First(m => m.TargetSettingName == target);
                void First(string target, Guid device, string label, string descriptor)
                {
                    var row = Row(target);
                    row.PrimarySourceDeviceGuid = Id(device);
                    row.PrimarySourceDeviceLabel = label;
                    row.LoadDescriptor(descriptor);
                }
                MappingSourceItem Added(string target, Guid device, string label, string descriptor, bool invert = false)
                {
                    var source = new MappingSourceItem
                    {
                        Kind = "Direct", DeviceGuid = Id(device), DeviceLabel = label, Descriptor = descriptor, Invert = invert,
                    };
                    Row(target).ExtraSources.Add(source);
                    return source;
                }
                const string Ds = "DualSense Wireless Controller", Kb = "Keyboard", Xb = "Xbox Series X Controller";

                First("ButtonA", ds, Ds, "Button 0");
                First("ButtonB", ds, Ds, "Button 1");
                Added("ButtonB", kb, Kb, "Button 32");
                Added("ButtonB", xb, Xb, "Button 1");
                First("ButtonX", ds, Ds, "Button 2");
                Row("ButtonX").PrimaryKindSource.Kind = "Toggle";
                Added("ButtonX", xb, Xb, "Button 2");
                First("ButtonY", ds, Ds, "Button 3");
                Added("ButtonY", ds, Ds, "Button 9");
                Row("ButtonY").CombineMode = "Custom";
                Row("ButtonY").CombineExpression = "a && !b";
                First("RightTrigger", ds, Ds, "Axis 5");
                var steps = Added("RightTrigger", kb, Kb, "");
                steps.Kind = "Incremental";
                steps.SetParamKey(MappingSourceItem.ParamRecordTarget.Up, "Button 87", Id(kb));
                steps.SetParamKey(MappingSourceItem.ParamRecordTarget.Down, "Button 83", Id(kb));
                Added("RightTrigger", xb, Xb, "Axis 5");
                First("LeftThumbAxisX", ds, Ds, "Axis 0");
                Added("LeftThumbAxisX", kb, Kb, "Button 68");
                Added("LeftThumbAxisX", kb, Kb, "Button 65", invert: true);
                Added("LeftThumbAxisX", xb, Xb, "Axis 0");
                First("RightThumbAxisY", ds, Ds, "Axis 4");
                var hold = Added("RightThumbAxisY", ds, Ds, "");
                hold.Kind = "InvertOnHold";
                hold.SetParamKey(MappingSourceItem.ParamRecordTarget.Modifier, "Button 9", Id(ds));
                First("LeftTrigger", ds, Ds, "Button 9");
                Added("LeftTrigger", ds, Ds, "Axis 1");
                Row("LeftTrigger").CombineMode = "StickTrim";

                var page = new PadPage { DataContext = vm };
                page.BindSteamVrState(new SettingsViewModel { IsSteamVrInstalled = true });
                var ground = drawing.Ground(page);
                vm.SelectedConfigTab = PadViewModel.MappingsTabIndex;
                drawing.Step("the page is made");

                // Levels as a held trigger and a pushed stick would read.
                void Levels()
                {
                    vm.FlushList();
                    foreach (var row in vm.Mappings)
                        foreach (var tag in row.LiveTags)
                        {
                            bool stick = tag.Text.Contains("Stick", StringComparison.Ordinal);
                            tag.IsCentered = stick;
                            tag.Level = stick ? 0.41 : tag.Text.Contains("Right Trigger", StringComparison.Ordinal) ? 0.62 : 0;
                            tag.LevelText = stick ? "-18%" : tag.Level > 0 ? "62%" : "0%";
                        }
                }
                var table = (DataGrid)page.FindName("MappingDataGrid");
                void Open(string target)
                {
                    table.SelectedItem = target == null ? null : Row(target);
                    Levels();
                }

                drawing.Picture(ground, "list-closed.png", Board, height, () => Open(null));
                foreach (string target in new[]
                         { "ButtonA", "ButtonB", "ButtonX", "ButtonY", "RightTrigger", "LeftThumbAxisX", "RightThumbAxisY", "LeftTrigger", "ButtonBack" })
                {
                    drawing.Picture(ground, "list-open-" + target.ToLowerInvariant() + ".png", Board, 1500, () =>
                    {
                        Open(target);
                        table.ScrollIntoView(Row(target));
                    });
                }
                Open(null);

                // Each mode on a first source, and a row with a gyro source.
                foreach (string kind in new[] { "RapidTrigger", "Incremental", "Ramped" })
                {
                    drawing.Picture(ground, "list-mode-" + kind.ToLowerInvariant() + ".png", Board, 1500, () =>
                    {
                        Row("ButtonA").PrimaryKindSource.Kind = kind;
                        Open("ButtonA");
                    });
                }
                Row("ButtonA").PrimaryKindSource.Kind = "Direct";
                Open(null);

                // A narrow window: the switches stand under their source.
                drawing.Picture(ground, "list-narrow-open.png", Narrow, 1500, () => Open("ButtonB"));
                Open(null);
                drawing.Picture(ground, "list-narrow.png", Narrow, height, () => Open(null));

                // The picture's view: a button picked, then a stick.
                drawing.Picture(ground, "picture-b.png", Board, 1500, () =>
                {
                    vm.SelectedConfigTab = PadViewModel.PictureTabIndex;
                    vm.PickedTarget = "ButtonB";
                });
                drawing.Picture(ground, "picture-stick.png", Board, 1500, () => vm.PickedTarget = "LeftThumbAxisX");
                vm.PickedTarget = null;
                vm.SelectedConfigTab = PadViewModel.MappingsTabIndex;

                // More devices than the list has columns for: the three that
                // are not connected fold, and a click opens them again.
                vm.MappedDevices.Add(Device(Guid.Parse("44444444-4444-4444-4444-444444444444"), "Logitech G29 Driving Force Racing Wheel", "Wheel", InputDeviceType.Driving, true));
                vm.MappedDevices.Add(Device(Guid.Parse("55555555-5555-5555-5555-555555555555"), "T.16000M", "FlightStick", InputDeviceType.Flight, true));
                vm.MappedDevices.Add(Device(Guid.Parse("66666666-6666-6666-6666-666666666666"), "Steam Controller", "Gamepad", InputDeviceType.Gamepad, false));
                vm.MappedDevices.Add(Device(Guid.Parse("77777777-7777-7777-7777-777777777777"), "Xbox Elite Wireless Controller Series 2", "Gamepad", InputDeviceType.Gamepad, false));
                drawing.Picture(ground, "list-folded.png", Board, height, () => Open(null));
                drawing.Picture(ground, "list-unfolded.png", Board, height, () =>
                {
                    vm.OpenAwayColumnsCommand.Execute(null);
                    Levels();
                });

                // Seven columns at their least width, and the widest numbers:
                // the bar gives way, and each number is whole (ListTagPanel).
                drawing.Picture(ground, "list-tight-levels.png", Board, 1500, () =>
                {
                    Levels();
                    foreach (var row in vm.Mappings)
                        foreach (var tag in row.LiveTags)
                        {
                            tag.Level = tag.IsCentered ? 0 : 1;
                            tag.LevelText = tag.IsCentered ? "-100%" : "100%";
                        }
                    table.ScrollIntoView(Row("RightThumbAxisY"));
                });
            });
        }

        /// <summary>Every element of type <typeparamref name="T"/> drawn
        /// under <paramref name="root"/>.</summary>
        private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
        {
            int n = VisualTreeHelper.GetChildrenCount(root);
            for (int i = 0; i < n; i++)
            {
                var child = VisualTreeHelper.GetChild(root, i);
                if (child is T match) yield return match;
                foreach (var below in Descendants<T>(child)) yield return below;
            }
        }

        /// <summary>Reach PadForge From the Web (#600 item 11): the
        /// Assistants card's More with the switch on, the Assistants on the
        /// Web card under it with ngrok running, the armed window, one web
        /// assistant allowed and the row for an assistant's own tunnel, then
        /// the question card of a web sign-in with its code. Against the
        /// Assistants-Web and Request-Cards boards.</summary>
        [Fact]
        public void DrawWebAccess()
        {
            Run("web", drawing =>
            {
                const double Board = 1440 - 264;
                var now = new DateTimeOffset(2026, 11, 24, 12, 44, 0, TimeSpan.Zero);
                var s = PadForge.Resources.Strings.Strings.Instance;
                using var host = new PadForge.Services.Automation.AutomationHost(new RecordingAutomationTarget(), new InlineAutomationUi(),
                    "PadForge.Tests.DrawWeb." + Guid.NewGuid().ToString("N"), _ => PadForge.Services.Automation.AutomationProgram.Unknown, () => now);
                var store = new PadForge.Services.Automation.Web.WebAccessStore();
                using var door = new PadForge.Services.Automation.Web.WebDoor(host, store, new WebTestLauncher { Id = 6100 },
                    () => @"C:\PadForge\PadForge.exe", "PadForge.Tests.DrawWeb." + Guid.NewGuid().ToString("N"), () => now);
                var view = new WebAccessViewModel(door, store, () => now)
                {
                    AskToTurnOn = () => true,
                    ClipboardSeam = _ => { },
                    OpenLinkSeam = _ => true,
                };
                var dash = new DashboardViewModel
                {
                    RemoteLink = new SettingsViewModel(),
                    DiscoverOpenXrRuntimes = () => Array.Empty<PadForge.Engine.Common.OpenXr.OpenXrRuntimeEntry>(),
                    AutomationExePath = @"C:\PadForge\PadForge.exe",
                    WebAccess = view,
                };
                dash.HeadTrackingFreeTrack = false;
                dash.HeadTrackingOpenXr = false;
                dash.AttachAutomation(host, drawing.App.Dispatcher);
                dash.AssistantInstallSeam = request => System.Threading.Tasks.Task.FromResult(new PadForge.Services.Install.InstallRun(0, null, "[]"));
                dash.EnableAutomation = true;
                dash.IsAutomationRunning = true;
                dash.AutomationLevel = PadForge.Services.Automation.AutomationLevel.ChangeSettings;
                dash.AutomationStatus = s.Automation_Status_NoPrograms;
                var page = new ExtrasPage { DataContext = dash };
                var ground = drawing.Ground(page);
                drawing.Step("the Extras page is made");

                // Off: the switch alone, under More.
                var more = (Expander)page.FindName("AutomationMore");
                drawing.Picture(ground, "web-off.png", Board, 1400, () => { page.Show("Automation"); more.IsExpanded = true; });

                // On: ngrok running with its address, cloudflared also found,
                // the armed window, claude.ai allowed.
                view.IsOn = true;
                door.Take(new System.Text.Json.Nodes.JsonObject { ["t"] = "port", ["port"] = 51234 });
                door.HelperState = PadForge.Services.Automation.Web.WebHelperState.Running;
                door.Take(new System.Text.Json.Nodes.JsonObject
                {
                    ["t"] = "found",
                    ["tunnels"] = new System.Text.Json.Nodes.JsonArray(
                        new System.Text.Json.Nodes.JsonObject { ["key"] = "ngrok", ["path"] = @"C:\Tools\ngrok.exe" },
                        new System.Text.Json.Nodes.JsonObject { ["key"] = "cloudflared", ["path"] = @"C:\Program Files (x86)\cloudflared\cloudflared.exe" }),
                });
                door.PickTunnel("ngrok");
                door.Take(new System.Text.Json.Nodes.JsonObject { ["t"] = "tunnel", ["key"] = "ngrok", ["state"] = "running", ["address"] = "https://quiet-lake-4b2c.ngrok-free.app" });
                store.Add(new PadForge.Services.Automation.Web.WebGrant
                {
                    Id = "g1", Origin = "claude.ai", Name = "Claude", Allowed = now.AddMinutes(-3), LastUsed = now,
                });
                // Its reach, held to its own devices and one picked, as the
                // board draws the row.
                door.SetGrantReach("g1", new PadForge.Services.Automation.ProgramReach
                {
                    Devices = new[] { new PadForge.Services.Automation.ReachDevice(Guid.NewGuid(), "Xbox Wireless Controller") },
                });
                door.Arm();
                view.Refresh();
                drawing.Picture(ground, "web-on.png", Board, 2100, () => { page.Show("Automation"); more.IsExpanded = true; });

                // Reach PadForge From This Network (#600 item 53): two
                // addresses, the port, one key with its reach, then the port
                // another program holds.
                PadForge.Services.Automation.Web.NetworkDoor.AddressesSeam = () => new[] { "192.168.1.24", "10.0.0.7" };
                try
                {
                    view.AskToTurnNetworkOn = () => true;
                    store.SetNetworkPort(47321);
                    view.IsNetworkOn = true;
                    store.AddKey(new PadForge.Services.Automation.Web.NetworkKey
                    {
                        Id = "k1", Name = "Office PC", Level = PadForge.Services.Automation.AutomationLevel.SendInputs,
                        Hash = PadForge.Services.Automation.Web.WebSecrets.Hash("pfn_x"), Made = now.AddMinutes(8), LastUsed = now.AddMinutes(11),
                    });
                    // The helper runs, as the page sees it once it connected.
                    door.HelperState = PadForge.Services.Automation.Web.WebHelperState.Running;
                    door.Take(new System.Text.Json.Nodes.JsonObject { ["t"] = "net", ["state"] = "listening", ["port"] = 47321 });
                    view.Refresh();
                    drawing.Picture(ground, "web-network.png", Board, 2600, () => { page.Show("Automation"); more.IsExpanded = true; });
                    door.Take(new System.Text.Json.Nodes.JsonObject { ["t"] = "net", ["state"] = "taken", ["port"] = 47321 });
                    view.Refresh();
                    drawing.Picture(ground, "web-network-taken.png", Board, 2600, () => { page.Show("Automation"); more.IsExpanded = true; });
                    drawing.PictureWindow(Views.NetworkAssistantDialog.ForKey("Office PC", "pfn_Q7m2vX9tR4wKc8Lz1HbE6yNaJ3sD", "http://192.168.1.24:47321/mcp"),
                        "web-network-key.png");
                    view.IsNetworkOn = false;
                }
                finally
                {
                    PadForge.Services.Automation.Web.NetworkDoor.AddressesSeam = null;
                }

                // The ChatGPT Secure MCP Tunnel (#600 DESIGN-2 N4), ready.
                door.KeptSeam = () => @"C:\PadForge\Work\TunnelClient\v0.0.21\tunnel-client.exe";
                door.PickTunnel(PadForge.Services.Automation.Web.TunnelClient.Key);
                store.SetRuntimeKey("QkxPQg==");
                store.SetTunnelId("tunnel_7f3c2a91e4b05d68");
                door.HelperState = PadForge.Services.Automation.Web.WebHelperState.Running;
                door.Take(new System.Text.Json.Nodes.JsonObject { ["t"] = "tunnel", ["key"] = PadForge.Services.Automation.Web.TunnelClient.Key, ["state"] = "ready" });
                view.Refresh();
                drawing.Picture(ground, "web-chatgpt.png", Board, 2100, () => { page.Show("Automation"); more.IsExpanded = true; });
                door.PickTunnel("ngrok");
                door.Take(new System.Text.Json.Nodes.JsonObject { ["t"] = "tunnel", ["key"] = "ngrok", ["state"] = "running", ["address"] = "https://quiet-lake-4b2c.ngrok-free.app" });
                view.Refresh();

                // The question card of a web sign-in.
                _ = door.AskAsync(new PadForge.Services.Automation.Web.WebSignIn("sid", "claude.ai", "Claude", "482913",
                    "quiet-lake-4b2c.ngrok-free.app", false, "https://claude.ai/oauth/doc", "https://claude.ai/api/mcp/auth_callback",
                    "https://quiet-lake-4b2c.ngrok-free.app/mcp"));
                drawing.PictureWindow(new RequestCard(dash.AutomationRequests, null, () => now.AddSeconds(13)), "web-card-signin.png");
                // The same question in Waiting for You, which leaves the
                // code to the card.
                drawing.Picture(ground, "web-waiting.png", Board, 2300, () => page.Show("Automation"));
                foreach (var waiting in dash.AutomationRequests.ToList()) waiting.DenyCommand.Execute(null);
            });
        }

        /// <summary>The question card's three kinds (#600): a program's first
        /// connection with both answers alike, a change that asks with its
        /// ember Allow, and a show while the window is behind with Not Now
        /// and Show. Then the guided pointer's callout beside a setting of the
        /// Settings page, held by its ring.</summary>
        [Fact]
        public void DrawAssistantCardsAndPointer()
        {
            Run("assistant", drawing =>
            {
                var now = new DateTimeOffset(2026, 11, 24, 12, 4, 0, TimeSpan.Zero);
                using var host = new PadForge.Services.Automation.AutomationHost(new RecordingAutomationTarget(), new InlineAutomationUi(),
                    "PadForge.Tests.DrawAssistant." + Guid.NewGuid().ToString("N"), _ => PadForge.Services.Automation.AutomationProgram.Unknown, () => now);
                var dash = new DashboardViewModel { RemoteLink = new SettingsViewModel() };
                dash.AttachAutomation(host, drawing.App.Dispatcher);
                var python = new PadForge.Services.Automation.AutomationProgram("Telemetry Bridge", 4300, "python.exe", @"C:\Python314\python.exe");
                var s = PadForge.Resources.Strings.Strings.Instance;
                host.Approvals.AskAsync(new PadForge.Services.Automation.ApprovalRequest(python,
                    string.Format(s.Automation_Ask_Consent_Format, "Telemetry Bridge", s.Extras_Automation_Level_Read),
                    new[]
                    {
                        string.Format(s.Automation_Consent_Running_Format, "python.exe", @"C:\Tools\telemetry_bridge.py"),
                        s.Automation_Consent_NotSigned, s.Automation_Consent_ReadsKeys, s.Automation_Consent_AsksOnce,
                    }) { Kind = PadForge.Services.Automation.ApprovalKind.Consent });
                drawing.PictureWindow(new RequestCard(dash.AutomationRequests, null, () => now.AddSeconds(8)), "assistant-card-consent.png");
                foreach (var waiting in dash.AutomationRequests.ToList()) waiting.DenyCommand.Execute(null);

                var claude = new PadForge.Services.Automation.AutomationProgram("Claude Code", 4400, "claude.exe");
                host.Approvals.AskAsync(new PadForge.Services.Automation.ApprovalRequest(claude,
                    string.Format(s.Automation_Ask_Show_Format, "Claude Code", "Steering Lock Feedback"),
                    new[] { string.Format(s.Automation_Ask_ShowWhere_Format, "Controller 1, Force Feedback") }) { Kind = PadForge.Services.Automation.ApprovalKind.Show });
                drawing.PictureWindow(new RequestCard(dash.AutomationRequests, null, () => now.AddSeconds(1)), "assistant-card-show.png");
                foreach (var waiting in dash.AutomationRequests.ToList()) waiting.DenyCommand.Execute(null);

                host.Approvals.AskAsync(new PadForge.Services.Automation.ApprovalRequest(claude,
                    s.Automation_Ask_UseOnly, new[] { s.Automation_Ask_Always }));
                drawing.PictureWindow(new RequestCard(dash.AutomationRequests, null, () => now.AddSeconds(2)), "assistant-card-change.png");
                foreach (var waiting in dash.AutomationRequests.ToList()) waiting.DenyCommand.Execute(null);

                // A program that asks to drive only its own devices
                // (#600 DESIGN-2 N3), and a change asked from a network
                // key (#600 item 53).
                var steer = new PadForge.Services.Automation.AutomationProgram("Steer Assist", 4500, "AutoHotkey64.exe", @"C:\AutoHotkey\AutoHotkey64.exe");
                host.Approvals.AskAsync(new PadForge.Services.Automation.ApprovalRequest(steer,
                    string.Format(s.Automation_Ask_Consent_Format, "Steer Assist", s.Extras_Automation_Level_SendInputs),
                    new[] { s.Automation_Consent_OwnDevices, s.Automation_Consent_ReadsKeys, s.Automation_Consent_AsksOnceReach })
                { Kind = PadForge.Services.Automation.ApprovalKind.Consent,
                  From = string.Format(s.Automation_Request_From_Format, @"AutoHotkey64.exe running C:\Scripts\steer.ahk, not signed") });
                drawing.PictureWindow(new RequestCard(dash.AutomationRequests, null, () => now.AddSeconds(5)), "assistant-card-reach.png");
                foreach (var waiting in dash.AutomationRequests.ToList()) waiting.DenyCommand.Execute(null);

                host.Approvals.AskAsync(new PadForge.Services.Automation.ApprovalRequest(claude, s.Automation_Ask_UseOnly, new[] { s.Automation_Ask_Always })
                { From = string.Format(s.Net_Asks_Today_Format, "Office PC", "192.168.1.30") });
                drawing.PictureWindow(new RequestCard(dash.AutomationRequests, null, () => now.AddSeconds(2)), "assistant-card-network.png");
                foreach (var waiting in dash.AutomationRequests.ToList()) waiting.DenyCommand.Execute(null);

                // The callout beside a switch of the Settings page.
                var settings = new SettingsPage { DataContext = new SettingsViewModel() };
                var window = new Window { Content = settings, Width = 1100, Height = 760 };
                var pointer = new PadForge.Services.Automation.AssistantPointer(() => window);
                drawing.PictureWindow(window, "assistant-pointer.png", () =>
                {
                    var toggle = PadForge.Search.SearchLocator.VisualDescendants(settings).OfType<System.Windows.Controls.Primitives.ToggleButton>()
                        .First(t => t.IsVisible && t is not System.Windows.Controls.RadioButton);
                    var row = PadForge.Search.SearchLocator.Up(toggle) as FrameworkElement ?? toggle;
                    pointer.Play("Claude Code", new[]
                    {
                        new PadForge.Services.Automation.AssistantPointer.Step { Words = "Start here, then turn this on.", Advance = PadForge.Services.Automation.AssistantAdvance.Click, Find = () => toggle },
                        new PadForge.Services.Automation.AssistantPointer.Step { Words = "Then this one.", Advance = PadForge.Services.Automation.AssistantAdvance.Next, Find = () => row },
                    });
                    PageRenderDump.Settle(drawing.App.Dispatcher);
                });
                pointer.Clear();
            });
        }

        /// <summary>The notes of #600 items 42 and 43, against the Notes
        /// board: Overlays, What Shows with the Controllers On or Off row, a
        /// burst's note in the flyout, a Custom Expression variable that
        /// reads a device's connection, and a Screen Overlay showing Offline
        /// Devices.</summary>
        [Fact]
        public void DrawDeviceOverlays()
        {
            Run("notes", drawing =>
            {
                const double Board = 1440 - 264;
                var savedDevices = PadForge.Common.Input.SettingsManager.UserDevices;
                var savedSettings = PadForge.Common.Input.SettingsManager.UserSettings;
                var savedCreated = (bool[])PadForge.Common.Input.SettingsManager.SlotCreated.Clone();
                var savedEnabled = (bool[])PadForge.Common.Input.SettingsManager.SlotEnabled.Clone();
                try
                {
                    PadForge.Common.Input.SettingsManager.UserDevices = new PadForge.Common.Input.DeviceCollection();
                    PadForge.Common.Input.SettingsManager.UserSettings = new PadForge.Common.Input.SettingsCollection();
                    PadForge.Common.Input.SettingsManager.SlotCreated[0] = PadForge.Common.Input.SettingsManager.SlotEnabled[0] = true;
                    PadForge.Engine.Data.UserDevice Device(string name, string path, int type, bool online)
                    {
                        var ud = new PadForge.Engine.Data.UserDevice
                        {
                            InstanceGuid = Guid.NewGuid(), InstanceName = name, ProductName = name,
                            DevicePath = path, CapType = type, IsOnline = online,
                        };
                        PadForge.Common.Input.SettingsManager.UserDevices.Items.Add(ud);
                        PadForge.Common.Input.SettingsManager.UserSettings.Items.Add(new PadForge.Engine.Data.UserSetting { InstanceGuid = ud.InstanceGuid, MapTo = 0 });
                        return ud;
                    }
                    var pad = Device("DualSense Wireless Controller", @"\\?\HID#VID_054C&PID_0CE6#8&1a2b3c&0&0000#{4d1e55b2-f16f-11cf-88cb-001111000030}", InputDeviceType.Gamepad, false);
                    Device("T.16000M", @"\\?\HID#VID_044F&PID_B10A#8&2b3c4d&0&0000#{4d1e55b2-f16f-11cf-88cb-001111000030}", InputDeviceType.Joystick, false);

                    // Overlays, What Shows.
                    var dash = new DashboardViewModel
                    {
                        DiscoverOpenXrRuntimes = () => Array.Empty<PadForge.Engine.Common.OpenXr.OpenXrRuntimeEntry>(),
                    };
                    var extras = new ExtrasPage { DataContext = dash };
                    var extrasGround = drawing.Ground(extras);
                    drawing.Picture(extrasGround, "notes-overlays.png", Board, 900, () => extras.Show("Overlays"));

                    // A note in the flyout's own window, drawn on the app's
                    // ground: a burst, and one pad's drop, its turn in place
                    // to the return and its count (#600 item 42).
                    var words = PadForge.Resources.Strings.Strings.Instance;
                    void Line(string file, Action<ProfileSwitchOverlay> show) => FlyoutLine(drawing, file, show);
                    Line("overlays-flyout-burst.png", f => f.ShowDeviceOverlay(string.Format(words.Main_DevicesDisconnectedNamed_Format, 2, "DualSense, T.16000M"), connected: false));
                    Line("overlays-flyout-drop.png", f => f.ShowDeviceOverlay(string.Format(words.Main_DeviceDisconnected_Format, "DualSense"), connected: false));
                    Line("overlays-flyout-back.png", f =>
                    {
                        f.ShowDeviceOverlay(string.Format(words.Main_DeviceDisconnected_Format, "DualSense"), connected: false);
                        f.UpdateDeviceOverlay(string.Format(words.Main_DeviceIsBack_Format, "DualSense"), connected: true, restartTime: true);
                    });
                    Line("overlays-flyout-count.png", f =>
                    {
                        f.ShowDeviceOverlay(string.Format(words.Main_DeviceDisconnected_Format, "DualSense"), connected: false);
                        f.UpdateDeviceOverlay(string.Format(words.Main_DeviceKeepsDisconnecting_Format, "DualSense", 3), connected: false, restartTime: true);
                    });

                    // The Custom Expression variable that reads the pad's
                    // connection: !a runs the macro when it disconnects.
                    var vm = new PadViewModel(0);
                    var macro = new MacroItem
                    {
                        Name = "DualSense Gone",
                        TriggerMode = MacroTriggerMode.CustomExpression,
                        TriggerExpression = "!a",
                    };
                    macro.TriggerExpressionVariables.Add(new MacroExpressionVariable { Spec = "con:" + pad.InstanceGuid });
                    vm.Macros.Add(macro);
                    var padPage = new PadPage { DataContext = vm };
                    padPage.BindSteamVrState(new SettingsViewModel { IsSteamVrInstalled = true });
                    var padGround = drawing.Ground(padPage);
                    vm.SelectedConfigTab = PadViewModel.MacrosTabIndex;
                    drawing.Picture(padGround, "notes-device-connection.png", Board, 1600, () => vm.SelectedMacro = macro);

                    // The Screen Overlay showing the mapped devices that are away.
                    var screens = new KeyboardScreenService(new SettingsViewModel(), null);
                    var overlay = PadForge.Common.Input.KeyboardScreens.KeyboardScreenInfo.Overlay(1);
                    object window = (Size?)new Size(320, 240);
                    drawing.PictureWindow(Make<KeyboardScreenDialog>(screens, overlay, new KeyboardScreenData { Mode = KeyboardScreenMode.OfflineDevices }, "Rocket League", null, window),
                        "notes-screen-overlay-offline.png");
                }
                finally
                {
                    PadForge.Common.Input.SettingsManager.UserDevices = savedDevices;
                    PadForge.Common.Input.SettingsManager.UserSettings = savedSettings;
                    Array.Copy(savedCreated, PadForge.Common.Input.SettingsManager.SlotCreated, savedCreated.Length);
                    Array.Copy(savedEnabled, PadForge.Common.Input.SettingsManager.SlotEnabled, savedEnabled.Length);
                }
            });
        }

        /// <summary>Runs <paramref name="body"/> beside the app's resources
        /// and theme, and draws into the folder PADFORGE_PAGE_RENDER_DIR
        /// names. Without that folder it does nothing.</summary>
        private static void Run(string what, Action<Drawing> body)
        {
            string dir = Environment.GetEnvironmentVariable("PADFORGE_PAGE_RENDER_DIR");
            if (string.IsNullOrEmpty(dir)) return;
            double scale = double.TryParse(Environment.GetEnvironmentVariable("PADFORGE_PAGE_RENDER_SCALE"),
                System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double asked) ? asked : 1.5;
            Directory.CreateDirectory(dir);
            WithApp((app, dispatcher) =>
            {
                var drawing = new Drawing(dir, scale, dispatcher) { App = app };
                // The light theme for the run when it is asked for, and the
                // dark one back after, which every other test stands in.
                bool light = PageRenderDump.PictureTheme() == ApplicationTheme.Light;
                if (light)
                {
                    PageRenderDump.ApplyTheme(ApplicationTheme.Light);
                    PadForge.Common.EmberTheme.ApplyAccent();
                }
                drawing.Step(what + ": the app's resources and theme are loaded");
                try { body(drawing); }
                catch (Exception error)
                {
                    drawing.Step(what + " failed: " + error);
                    throw;
                }
                finally
                {
                    if (light)
                    {
                        PageRenderDump.ApplyTheme(ApplicationTheme.Dark);
                        PadForge.Common.EmberTheme.ApplyAccent();
                    }
                }
            }, TimeSpan.FromMinutes(8), "The page render timed out. See steps.txt in the folder.");
        }

        /// <summary>Runs <paramref name="body"/> on an STA thread beside the
        /// app's resources in the dark theme, and puts the process back with
        /// no application after, as PageRenderDump does. A test that makes a
        /// page whose markup names the app's resources runs in it too, from
        /// the WpfApplicationSingleton collection.</summary>
        internal static void WithApp(Action<App, Dispatcher> body, TimeSpan limit, string timedOut)
        {
            Exception failure = null;
            var thread = new Thread(() => failure = BesideTheApp(body)) { IsBackground = true };
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            Assert.True(thread.Join(limit), timedOut);
            if (failure != null) ExceptionDispatchInfo.Capture(failure).Throw();
        }

        /// <summary>The same on the thread that calls, which is an STA thread and
        /// ends after this. Gives what went wrong, or null.</summary>
        internal static Exception BesideTheApp(Action<App, Dispatcher> body)
        {
            Exception failure = null;
            var dispatcher = Dispatcher.CurrentDispatcher;
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
            try
            {
                PageRenderDump.SetResourceAssembly(typeof(App).Assembly);
                var app = PageRenderDump.MakeAppThatNeverStarts(dispatcher);
                app.InitializeComponent();
                // The app's startup, which never runs here, shuts it down
                // only when asked. Without that, a window the dump closes
                // is the app's last, and the app shuts down under the next.
                app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
                PageRenderDump.ApplyTheme(ApplicationTheme.Dark);
                PadForge.Common.EmberTheme.ApplyAccent();
                body(app, dispatcher);
            }
            catch (Exception error) { failure = error; }
            finally
            {
                try
                {
                    PairDeviceDialogSerialTests.ReleaseApplication();
                    PageRenderDump.SetResourceAssembly(null);
                }
                catch (Exception error) { failure ??= error; }
                dispatcher.InvokeShutdown();
            }
            return failure;
        }

        /// <summary>A folder to draw into, and the means to draw a page or a
        /// window there.</summary>
        private sealed class Drawing
        {
            private readonly string _dir;
            private readonly double _scale;
            private readonly Dispatcher _dispatcher;

            internal Drawing(string dir, double scale, Dispatcher dispatcher)
            {
                _dir = dir;
                _scale = scale;
                _dispatcher = dispatcher;
            }

            internal App App { get; set; }

            /// <summary>The folder the pictures go to.</summary>
            internal string Folder => _dir;

            /// <summary>Pictures a control that is no window, at the size it
            /// asks for, with <paramref name="around"/> of the app's ground
            /// on each side.</summary>
            internal void PictureControl(FrameworkElement control, string file, double around = 24)
            {
                var ground = Ground(new Border { Padding = new Thickness(around), Child = control });
                // Rows come and go with the data, which is there only after a first layout.
                var any = new Size(double.PositiveInfinity, double.PositiveInfinity);
                ground.Measure(any);
                ground.Arrange(new Rect(ground.DesiredSize));
                PageRenderDump.Settle(_dispatcher);
                ground.Measure(any);
                Picture(ground, file, Math.Ceiling(ground.DesiredSize.Width), Math.Ceiling(ground.DesiredSize.Height));
            }

            internal void Step(string what)
                => File.AppendAllText(Path.Combine(_dir, "steps.txt"), DateTime.Now.ToString("HH:mm:ss.fff") + " " + what + Environment.NewLine);

            /// <summary>The page on the ground the window gives a page, with
            /// the text color and the font the main window gives everything
            /// in it. All three follow the theme.</summary>
            internal Border Ground(FrameworkElement page)
            {
                var ground = new Border { Child = page };
                ground.SetResourceReference(Border.BackgroundProperty, "ApplicationBackgroundBrush");
                ground.SetResourceReference(TextElement.ForegroundProperty, "TextFillColorPrimaryBrush");
                ground.SetResourceReference(TextElement.FontFamilyProperty, "BodyFontFamily");
                return ground;
            }

            /// <summary>Runs the window's thread until <paramref name="task"/>
            /// is done, so what it answers on that thread is in before a
            /// picture. Throws when it is not done within 30 seconds.</summary>
            internal void Wait(System.Threading.Tasks.Task task)
            {
                var frame = new DispatcherFrame();
                task.ContinueWith(_ => _dispatcher.BeginInvoke(new Action(() => frame.Continue = false)), System.Threading.Tasks.TaskScheduler.Default);
                var limit = new DispatcherTimer(TimeSpan.FromSeconds(30), DispatcherPriority.Normal, (_, _) => frame.Continue = false, _dispatcher);
                limit.Start();
                if (!task.IsCompleted) Dispatcher.PushFrame(frame);
                limit.Stop();
                if (!task.IsCompleted) throw new TimeoutException("the review's scrub check did not answer in 30 seconds");
                task.GetAwaiter().GetResult();
            }

            /// <summary>Shows a state, lets it settle, and pictures the page
            /// at the size, then logs its lost lookups.</summary>
            internal void Picture(FrameworkElement ground, string file, double width, double height, Action show = null)
            {
                show?.Invoke();
                Lay(ground, width, height);
                PageRenderDump.Settle(_dispatcher);
                Lay(ground, width, height);
                Save(ground, file, width, height);
                Lookups(ground, file);
            }

            /// <summary>Shows a window off every screen without activating
            /// it, pictures it on the app's ground once it settles, and
            /// closes it. <paramref name="whenShown"/> runs on the settled
            /// window, for a state that lasts a moment (a row lit for a
            /// second), and the picture is taken as soon as what it queued
            /// has run.</summary>
            internal void PictureWindow(Window window, string file, Action whenShown = null)
            {
                window.WindowStartupLocation = WindowStartupLocation.Manual;
                window.ShowActivated = false;
                window.ShowInTaskbar = false;
                window.Left = -32000;
                window.Top = -32000;
                window.Show();
                try
                {
                    PageRenderDump.Settle(_dispatcher);
                    if (whenShown != null)
                    {
                        whenShown();
                        _dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
                    }
                    window.UpdateLayout();
                    double width = window.ActualWidth, height = window.ActualHeight;
                    var shot = new RenderTargetBitmap((int)Math.Round(width * _scale), (int)Math.Round(height * _scale),
                        96 * _scale, 96 * _scale, PixelFormats.Pbgra32);
                    shot.Render(window);
                    // The window's backdrop is the system's, which a picture
                    // does not hold, so the ground goes under it.
                    var composed = new DrawingVisual();
                    using (var context = composed.RenderOpen())
                    {
                        context.DrawRectangle((Brush)App.FindResource("SteelGroundBrush"), null, new Rect(0, 0, width, height));
                        context.DrawImage(shot, new Rect(0, 0, width, height));
                    }
                    var bitmap = new RenderTargetBitmap(shot.PixelWidth, shot.PixelHeight, 96 * _scale, 96 * _scale, PixelFormats.Pbgra32);
                    bitmap.Render(composed);
                    Write(bitmap, file);
                    Step(FormattableString.Invariant($"drew {file}, {width:0.#} by {height:0.#}"));
                    Lookups(window, file);
                }
                finally { window.Close(); }
            }

            private static void Lay(FrameworkElement ground, double width, double height)
            {
                PageRenderDump.Flush(ground);
                ground.Measure(new Size(width, height));
                ground.Arrange(new Rect(0, 0, width, height));
                ground.UpdateLayout();
            }

            private void Save(FrameworkElement ground, string file, double width, double height)
            {
                var bitmap = new RenderTargetBitmap((int)Math.Round(width * _scale), (int)Math.Round(height * _scale),
                    96 * _scale, 96 * _scale, PixelFormats.Pbgra32);
                bitmap.Render(ground);
                Write(bitmap, file);
                Step(FormattableString.Invariant($"drew {file} at {width:0.#} by {height:0.#}"));
            }

            private void Write(BitmapSource bitmap, string file)
            {
                var png = new PngBitmapEncoder();
                png.Frames.Add(BitmapFrame.Create(bitmap));
                using var stream = File.Create(Path.Combine(_dir, file));
                png.Save(stream);
            }

            private void Lookups(DependencyObject root, string file)
            {
                var lost = PageRenderDump.LostLookups(root);
                File.AppendAllLines(Path.Combine(_dir, "lookups.txt"),
                    new[] { file + ": " + lost.Count + " lookups found nothing" }.Concat(lost.Select(l => "   " + l)));
            }
        }
    }
}
