using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using PadForge.Engine;
using PadForge.Models2D;
using PadForge.Resources.Strings;
using PadForge.ViewModels;
using Wpf.Ui.Appearance;

namespace PadForge.Views
{
    /// <summary>
    /// The capacitive touch sensors of a Valve slot, as controls over the 2D
    /// and 3D previews: the stick tops on the Steam Deck and the 2026 Steam
    /// Controller, and the grips on the 2026 pad (HIDMaestro 1.12.0). The
    /// front art has no place to click them: a stick cap's click is the stick
    /// button, and the grips have no art. Each capsule lights while its output
    /// is on, a click records its row, and it flashes while the row records,
    /// as every other preview control does.
    ///
    /// <para>The row lies at the picture's foot, in the middle. Both previews
    /// keep the controller and its labels clear of it
    /// (<see cref="FootRow"/>).</para>
    /// </summary>
    public sealed class TouchSensorStrip : UserControl, IPictureWithPick
    {
        /// <summary>The capacitive roles, in the order the capsules show.</summary>
        internal static readonly string[] Roles = { "LeftStickTouch", "RightStickTouch", "LeftGripTouch", "RightGripTouch" };

        /// <summary>Raised with the role a capsule records, in the preview
        /// element grammar PadPage translates to the slot's raw row.</summary>
        public event EventHandler<string> ControllerElementRecordRequested;

        /// <summary>Raised when the capsules were made again (#574).</summary>
        public event EventHandler PickBoundsChanged;

        private static SolidColorBrush Frozen(byte a, byte r, byte g, byte b)
        {
            var brush = new SolidColorBrush(Color.FromArgb(a, r, g, b));
            brush.Freeze();
            return brush;
        }

        // Ember (#175), the color every lit preview control takes, with
        // its light and its flash. A theme's accent takes their place
        // (#591).
        private static Brush LitBrush => PadForge.Common.Themes.ThemeLook.Solid("TouchStripLit", () => PadForge.Common.Themes.ThemeLook.Accent);
        private static Brush HoverBrush => PadForge.Common.Themes.ThemeLook.Solid("TouchStripHover", () => PadForge.Common.Themes.ThemeLook.AccentLight);
        private static Brush FlashBrush => PadForge.Common.Themes.ThemeLook.Solid("TouchStripFlash", () => PadForge.Common.Themes.ThemeLook.AccentFlash);
        private static readonly Brush RestBrush = Frozen(0x30, 0x88, 0x88, 0x88);
        private static readonly Brush EdgeBrush = Frozen(0x60, 0x88, 0x88, 0x88);

        private readonly CapsuleLines _panel = new();
        private readonly Dictionary<string, Border> _capsules = new(StringComparer.Ordinal);
        private readonly HashSet<string> _hovered = new(StringComparer.Ordinal);
        private PadViewModel _vm;
        private string _flashRole;
        private bool _flashOn;
        private DispatcherTimer _flashTimer;

        public TouchSensorStrip()
        {
            // The sensors stand as on the controller, the left ones at the
            // left, in a right-to-left language too, as the picture over them
            // and its labels do.
            _panel.FlowDirection = FlowDirection.LeftToRight;
            Content = _panel;
            Visibility = Visibility.Collapsed;
            AutomationProperties.SetAutomationId(this, "TouchSensorStrip");
            // Subscribed only while loaded, so a page that leaves the tree
            // does not stay reachable from its slot's view model.
            DataContextChanged += (s, e) => { if (IsLoaded) Attach(DataContext as PadViewModel); };
            Loaded += (s, e) => Attach(DataContext as PadViewModel);
            Unloaded += (s, e) => Attach(null);
            // A lit, hovered or flashing capsule holds the look's brushes, so
            // a look put on while the strip shows paints every capsule again
            // (#591).
            PadForge.Common.Themes.ThemeTokens.Follow(this, PaintAll);
            // Each capsule carries its label as text, so a language switch
            // rebuilds them: the view model's own refresh raises none of the
            // properties the strip rebuilds on. Held weakly by Strings.
            Strings.CultureChanged += OnCultureChanged;
        }

        private void OnCultureChanged()
        {
            if (!Dispatcher.CheckAccess())
            {
                Dispatcher.BeginInvoke(new Action(OnCultureChanged));
                return;
            }
            if (_vm != null) Rebuild();
        }

        /// <summary>What the row takes of the picture's foot: its width, in
        /// the middle, and how far up it reaches with the room under it.
        /// Nothing on a slot with no touch sensors.</summary>
        internal Size FootRow => Visibility == Visibility.Visible && ActualHeight > 0
            ? new Size(ActualWidth, ActualHeight + Margin.Bottom) : default;

        /// <summary>Lays the capsules in lines, each in the middle: all of
        /// them on one where they fit, else the sticks over the grips, else
        /// one under the other. In half of the languages the four are wider
        /// than the picture of the smallest window.</summary>
        private sealed class CapsuleLines : Panel
        {
            private const double LineGap = 4;

            private int _perLine = 1;

            private IEnumerable<UIElement[]> Lines(int perLine) => InternalChildren.Cast<UIElement>().Chunk(perLine);

            private static double WidthOf(UIElement[] line) => line.Sum(capsule => capsule.DesiredSize.Width);

            private static double HeightOf(UIElement[] line) => line.Max(capsule => capsule.DesiredSize.Height);

            protected override Size MeasureOverride(Size available)
            {
                if (InternalChildren.Count == 0) return default;
                foreach (UIElement capsule in InternalChildren)
                    capsule.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                _perLine = new[] { InternalChildren.Count, 2, 1 }
                    .First(count => count == 1 || Lines(count).All(line => WidthOf(line) <= available.Width));
                var lines = Lines(_perLine).ToList();
                return new Size(lines.Max(WidthOf), lines.Sum(HeightOf) + LineGap * (lines.Count - 1));
            }

            protected override Size ArrangeOverride(Size final)
            {
                double top = 0;
                foreach (var line in Lines(_perLine))
                {
                    double left = (final.Width - WidthOf(line)) / 2, height = HeightOf(line);
                    foreach (var capsule in line)
                    {
                        capsule.Arrange(new Rect(left, top, capsule.DesiredSize.Width, height));
                        left += capsule.DesiredSize.Width;
                    }
                    top += height + LineGap;
                }
                return final;
            }
        }

        /// <summary>The touch roles a slot's capsules show: the capacitive
        /// roles its Valve wire table carries, none on any other slot.</summary>
        internal static IReadOnlyList<string> RolesFor(VirtualControllerType type, string profileId)
        {
            var roles = new List<string>(Roles.Length);
            if (type != VirtualControllerType.Extended || string.IsNullOrEmpty(profileId)) return roles;
            foreach (string role in Roles)
                if (NintendoPreviewMap.IndexOf(profileId, role) >= 0) roles.Add(role);
            return roles;
        }

        /// <summary>The role a recording target names, or null: a Valve slot
        /// records its raw grid rows (RawBtn18), which name a role through
        /// the wire table.</summary>
        internal static string RoleOf(string recordingTarget, string profileId)
        {
            if (string.IsNullOrEmpty(recordingTarget)) return null;
            string role = recordingTarget.StartsWith("Raw", StringComparison.Ordinal)
                ? NintendoPreviewMap.ToPreview(recordingTarget, profileId)
                : recordingTarget;
            return Array.IndexOf(Roles, role) >= 0 ? role : null;
        }

        internal static string LabelOf(string role)
        {
            var s = Strings.Instance;
            return role switch
            {
                "LeftStickTouch" => s.Mapping_CapSenseLeftStickTouch,
                "RightStickTouch" => s.Mapping_CapSenseRightStickTouch,
                "LeftGripTouch" => s.Mapping_CapSenseLeftGripTouch,
                "RightGripTouch" => s.Mapping_CapSenseRightGripTouch,
                _ => role,
            };
        }

        private bool IsOn(string role) => _vm != null && role switch
        {
            "LeftStickTouch" => _vm.LeftStickTouch,
            "RightStickTouch" => _vm.RightStickTouch,
            "LeftGripTouch" => _vm.LeftGripTouch,
            "RightGripTouch" => _vm.RightGripTouch,
            _ => false,
        };

        private void Attach(PadViewModel vm)
        {
            if (_vm != null) _vm.PropertyChanged -= OnVmPropertyChanged;
            _vm = vm;
            if (_vm != null) _vm.PropertyChanged += OnVmPropertyChanged;
            Rebuild();
        }

        private void OnVmPropertyChanged(object sender, PropertyChangedEventArgs e)
        {
            // The view model raises from the poll's UI tick and from
            // configuration changes. Anything off the UI thread comes back
            // to it.
            if (!Dispatcher.CheckAccess())
            {
                Dispatcher.BeginInvoke(() => OnVmPropertyChanged(sender, e));
                return;
            }
            switch (e.PropertyName)
            {
                case nameof(PadViewModel.OutputType):
                case nameof(PadViewModel.ProfileId):
                case null:
                case "":
                    Rebuild();
                    break;
                case nameof(PadViewModel.CurrentRecordingTarget):
                    UpdateFlash(_vm?.CurrentRecordingTarget);
                    break;
                case nameof(PadViewModel.LeftStickTouch):
                case nameof(PadViewModel.RightStickTouch):
                case nameof(PadViewModel.LeftGripTouch):
                case nameof(PadViewModel.RightGripTouch):
                    Paint(e.PropertyName);
                    break;
            }
        }

        private void Rebuild()
        {
            StopFlash();
            _panel.Children.Clear();
            _capsules.Clear();
            _hovered.Clear();
            IReadOnlyList<string> roles = _vm == null ? Array.Empty<string>() : RolesFor(_vm.OutputType, _vm.ProfileId);
            foreach (string role in roles)
            {
                string label = LabelOf(role);
                var text = new TextBlock { Text = label, FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
                // The words keep the language's direction.
                text.SetBinding(FlowDirectionProperty, new System.Windows.Data.Binding(nameof(FlowDirection)) { Source = this });
                var capsule = new Border
                {
                    Child = text,
                    CornerRadius = new CornerRadius(10),
                    BorderThickness = new Thickness(1),
                    Padding = new Thickness(9, 2, 9, 3),
                    Margin = new Thickness(3, 0, 3, 0),
                    Cursor = Cursors.Hand,
                    ToolTip = label,
                };
                AutomationProperties.SetAutomationId(capsule, "TouchSensor_" + role);
                AutomationProperties.SetName(capsule, label);
                string r = role;
                capsule.MouseEnter += (s, e) => { _hovered.Add(r); Paint(r); };
                capsule.MouseLeave += (s, e) => { _hovered.Remove(r); Paint(r); };
                capsule.MouseLeftButtonDown += (s, e) =>
                {
                    ControllerElementRecordRequested?.Invoke(this, r);
                    e.Handled = true;
                };
                _capsules[role] = capsule;
                _panel.Children.Add(capsule);
                Paint(role);
            }
            Visibility = _capsules.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            UpdateFlash(_vm?.CurrentRecordingTarget);
            PickBoundsChanged?.Invoke(this, EventArgs.Empty);
        }

        /// <summary>Where a target's capsule is drawn (#574), for the page's
        /// ring on the picked control. A capsule's ends are round.</summary>
        public bool TryGetPickBounds(string target, out Rect bounds, out bool round)
        {
            bounds = default;
            round = true;
            string role = RoleOf(target, _vm?.ProfileId);
            return role != null && _capsules.TryGetValue(role, out var capsule)
                && PicturePick.TryMap(capsule, this, PicturePick.OwnRect(capsule), out bounds);
        }

        /// <summary>One capsule's look: the flash while its row records, ember
        /// while its output is on, a warm edge under the pointer. On a fill the
        /// words have the ink of an ember button. Under a contrast theme the
        /// fill is the highlight's, and that ink the highlight's text, so a
        /// capsule whose row records changes between the highlight and its
        /// look at rest.</summary>
        private void Paint(string role)
        {
            if (!_capsules.TryGetValue(role, out var capsule)) return;
            bool flashing = _flashRole == role && _flashOn;
            bool contrast = ApplicationThemeManager.GetAppTheme() == ApplicationTheme.HighContrast;
            bool lit = flashing || (IsOn(role) && !(contrast && _flashRole == role));
            if (lit && contrast) capsule.SetResourceReference(Border.BackgroundProperty, "EmberBrush");
            else capsule.Background = flashing ? FlashBrush : lit ? LitBrush : RestBrush;
            ((TextBlock)capsule.Child).SetResourceReference(TextBlock.ForegroundProperty, lit ? "EmberInkBrush" : "TextFillColorPrimaryBrush");
            capsule.BorderBrush = _hovered.Contains(role) || _flashRole == role ? HoverBrush : EdgeBrush;
        }

        private void PaintAll()
        {
            foreach (string role in _capsules.Keys) Paint(role);
        }

        private void UpdateFlash(string recordingTarget)
        {
            string role = _vm == null ? null : RoleOf(recordingTarget, _vm.ProfileId);
            if (role == _flashRole) return;
            StopFlash();
            if (role == null || !_capsules.ContainsKey(role)) return;
            _flashRole = role;
            _flashOn = true;
            _flashTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
            _flashTimer.Tick += (s, e) => { _flashOn = !_flashOn; Paint(_flashRole); };
            _flashTimer.Start();
            Paint(role);
        }

        private void StopFlash()
        {
            if (_flashTimer != null) { _flashTimer.Stop(); _flashTimer = null; }
            string was = _flashRole;
            _flashRole = null;
            _flashOn = false;
            if (was != null) Paint(was);
        }
    }
}
