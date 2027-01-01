using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
using PadForge.Common.Shells;
using PadForge.Views;

namespace PadForge.Models3D
{
    /// <summary>A still picture of a controller's 3D model (#574, the
    /// world-class pass), for a Home card's stage: the model the
    /// controller's page shows, at rest, from where that page's camera
    /// stands by default and under that page's lights. The page's view
    /// frames the model with ControllerModelFraming, and so does this, so
    /// the two show the same controller the same way.
    ///
    /// <para>The model is made, drawn once to a bitmap with no window and
    /// let go. The bitmap is drawn large, with clear ground: the one who
    /// asks cuts it to the controller and makes it the size it needs,
    /// which also smooths the edges a 3D drawing to a bitmap leaves
    /// rough.</para></summary>
    internal static class ControllerStill
    {
        /// <summary>The size the model is drawn at, three times the room a
        /// stage's picture has.</summary>
        internal const int DrawWidth = 1056, DrawHeight = 696;

        /// <summary>The finish a family's model takes for a choice: the
        /// choice when the family has it or it is a shell of the user's that
        /// can be shown, the family's first when it is neither, and null for
        /// a family that lists no finish.</summary>
        internal static string FinishFor(string family, string chosen)
        {
            if (ShellCatalog.IsUserId(chosen) && ShellCatalog.Usable(family, chosen) != null) return chosen;
            var (ids, _) = ControllerModelBase.Appearances(family);
            if (ids == null || ids.Length == 0) return null;
            return chosen != null && System.Array.IndexOf(ids, chosen) >= 0 ? chosen : ids[0];
        }

        /// <summary>Draws a family's model in a finish. The bitmap is
        /// frozen. Call it on a thread with a dispatcher: StagePictures
        /// draws it on a thread of its own (MakeStillOnAWorker).
        ///
        /// <para>One still serves every preset drawn with the model, so the
        /// model wires its extra controls and the still marks them all. A
        /// card leaves out the marks of the ones its preset lacks
        /// (StagePictures.StillMarksFor).</para></summary>
        internal static BitmapSource Render(string family, string finish)
        {
            var model = ControllerModelBase.Create(family, finish, extraControls: true);
            bool kept = false;
            try
            {
                var still = Render(model, family, out var live);
                if (live != null)
                {
                    s_live.Add(still, live);
                    kept = true;
                }
                return still;
            }
            finally
            {
                // The live model holds the model's parts, frozen, and
                // disposing it would empty them.
                if (!kept) model.Dispose();
            }
        }

        /// <summary>The live model drawn with a still this class drew
        /// (<see cref="LiveModel"/>), or null: for a picture this class did
        /// not draw, and for a model whose parts cannot be frozen.</summary>
        internal static LiveModel LiveModelOf(BitmapSource still)
            => still != null && s_live.TryGetValue(still, out var live) ? live : null;

        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<BitmapSource, LiveModel> s_live = new();

        /// <summary>Draws a family's model in a finish at a size of the
        /// asker's, for a line of the colorway list: the same view and
        /// lights, with no marks and no live model. The bitmap is frozen.
        /// Call it on a thread with a dispatcher.</summary>
        internal static BitmapSource Small(string family, string finish, int width, int height)
        {
            var model = ControllerModelBase.Create(family, finish, extraControls: true);
            try
            {
                Matrix3D placement = ControllerModelFraming.Placement(model.model3DGroup.Bounds, model.ModelScale);
                var viewport = Stage(model, placement, width, height, out var shown);
                var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
                bitmap.Render(viewport);
                bitmap.Freeze();
                shown.Content = null;
                return bitmap;
            }
            finally
            {
                model.Dispose();
            }
        }

        private static BitmapSource Render(ControllerModelBase model, string family, out LiveModel live)
        {
            Matrix3D placement = ControllerModelFraming.Placement(model.model3DGroup.Bounds, model.ModelScale);
            var viewport = Stage(model, placement, DrawWidth, DrawHeight, out var shown);
            var bitmap = new RenderTargetBitmap(DrawWidth, DrawHeight, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(viewport);
            bitmap.Freeze();

            // Where each control is drawn, as the page's view finds it:
            // the model's place, then the camera, then the viewport.
            Matrix3D toScreen = placement;
            toScreen.Append(HelixToolkit.Wpf.Viewport3DHelper.GetTotalTransform(viewport));
            s_marks.Add(bitmap, ReadMarks(model, toScreen));
            s_extraRoles.Add(bitmap, System.Linq.Enumerable.ToArray(model.ExtraControlRoles));

            // The model leaves the drawing's viewport before it is frozen.
            shown.Content = null;
            live = LiveModel.From(model, family, placement, ((PerspectiveCamera)viewport.Camera).Position);
            return bitmap;
        }

        /// <summary>The viewport a model is drawn in, laid out at a size,
        /// with the page's camera and lights.</summary>
        private static Viewport3D Stage(ControllerModelBase model, Matrix3D placement, int width, int height, out ModelVisual3D shown)
        {
            var outline = ControllerModelFraming.Measure(model.model3DGroup, placement);
            var (distance, lift) = ControllerModelFraming.Fit(outline, width, height);

            // A controller looks the same in every language. The viewport
            // stands in no window, so nothing above it could mirror it, and
            // it says so itself all the same.
            var viewport = new Viewport3D
            {
                FlowDirection = FlowDirection.LeftToRight,
                Width = width,
                Height = height,
                Camera = new PerspectiveCamera
                {
                    Position = ControllerModelFraming.CameraAt(distance, lift),
                    LookDirection = ControllerModelFraming.Look,
                    UpDirection = ControllerModelFraming.Up,
                    FieldOfView = ControllerModelFraming.FieldOfView,
                },
            };
            // The page's lights (ControllerModelView.xaml): the sun, a
            // head light at 0.35 that shines the way the camera looks, and
            // the ember light from behind and below.
            viewport.Children.Add(new HelixToolkit.Wpf.SunLight());
            var lights = new Model3DGroup();
            lights.Children.Add(new DirectionalLight(HeadLight, ControllerModelFraming.Look));
            lights.Children.Add(new DirectionalLight(RimLight, new Vector3D(0, -0.7, 0.7)));
            viewport.Children.Add(new ModelVisual3D { Content = lights });
            shown = new ModelVisual3D { Content = model.model3DGroup, Transform = new MatrixTransform3D(placement) };
            viewport.Children.Add(shown);

            viewport.Measure(new Size(width, height));
            viewport.Arrange(new Rect(0, 0, width, height));
            viewport.UpdateLayout();
            return viewport;
        }

        /// <summary>The roles of the model's extra controls
        /// (ControllerModelBase.ExtraControlRoles) in a still this class
        /// drew. Nothing for a picture this class did not draw.</summary>
        internal static System.Collections.Generic.IReadOnlyList<string> ExtraRolesOf(BitmapSource still)
            => still != null && s_extraRoles.TryGetValue(still, out var roles) ? roles : System.Array.Empty<string>();

        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<BitmapSource, string[]> s_extraRoles = new();

        /// <summary>Where each control is drawn in a still this class
        /// drew, in the still's pixels: the buttons the page's view lights,
        /// the two triggers and the two sticks' caps. A control the body
        /// hides has no mark. Nothing for a picture this class did not
        /// draw.</summary>
        internal static System.Collections.Generic.IReadOnlyList<Common.StillMark> MarksOf(BitmapSource still)
            => still != null && s_marks.TryGetValue(still, out var marks) ? marks : Common.StillMarks.None;

        /// <summary>The marks of each still, kept for as long as the still
        /// is.</summary>
        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<BitmapSource, Common.StillMark[]> s_marks = new();

        private static Common.StillMark[] ReadMarks(ControllerModelBase model, Matrix3D toScreen)
        {
            var marks = new System.Collections.Generic.List<Common.StillMark>();
            void Add(string role, System.Collections.Generic.IReadOnlyList<Model3DGroup> parts)
            {
                if (parts == null || parts.Count == 0) return;
                var shape = ControllerModelPickBox.Read(model.model3DGroup, parts, model.DefaultMaterials);
                if (ControllerModelPickBox.TryGetBox(shape, toScreen, out Rect box))
                    marks.Add(new Common.StillMark(role, box));
            }
            void AddPart(string role, Model3DGroup part)
            {
                if (part != null) Add(role, new[] { part });
            }
            foreach (var (role, parts) in model.ButtonMap)
                if (Common.StillMarks.Reads(role)) Add(role, parts);
            AddPart(Common.StillMarks.LeftTrigger, model.LeftShoulderTrigger);
            AddPart(Common.StillMarks.RightTrigger, model.RightShoulderTrigger);
            AddPart(Common.StillMarks.LeftStick, model.LeftThumb);
            AddPart(Common.StillMarks.RightStick, model.RightThumb);
            return marks.ToArray();
        }

        /// <summary>The head light's gray: 0.35 of white, as the page's
        /// DirectionalHeadLight makes it.</summary>
        internal static readonly Color HeadLight = Color.FromRgb(89, 89, 89);

        /// <summary>The ember light's color, the page's own.</summary>
        internal static readonly Color RimLight = Color.FromRgb(0x5A, 0x32, 0x1C);
    }
}
