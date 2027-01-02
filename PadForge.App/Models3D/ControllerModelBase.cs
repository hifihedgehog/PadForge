// 3D controller model system adapted from Handheld Companion
// https://github.com/Valkirie/HandheldCompanion
// Copyright (c) CasperH2O, Lesueur Benjamin, trippyone
// Licensed under CC BY-NC-SA 4.0
//
// Modifications for PadForge: PadSetting-based button mapping,
// embedded resource loading, click-to-record hit testing.

using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using HelixToolkit.Wpf;
using PadForge.Common.Shells;

namespace PadForge.Models3D
{
    /// <summary>
    /// Base class for 3D controller models. Each subclass represents a
    /// controller type (Xbox 360, DS4) with its own meshes, colors, and
    /// rotation points. Adapted from Handheld Companion's IModel.
    /// </summary>
    public abstract class ControllerModelBase : IDisposable
    {
        // ─────────────────────────────────────────────
        //  Button / click mapping
        // ─────────────────────────────────────────────

        /// <summary>PadSetting property name → list of Model3DGroups for highlighting.</summary>
        public Dictionary<string, List<Model3DGroup>> ButtonMap = new();

        /// <summary>Model3DGroup → PadSetting name for hit-test click-to-record.</summary>
        public Dictionary<Model3DGroup, string> ClickMap = new();

        /// <summary>Surfaces whose hover resolves BY QUADRANT rather than as
        /// one target. The four names are up, down, left and right in model
        /// space (X across the face, +Z toward its top edge).
        ///
        /// <para>A stick's cap is the usual case: its quadrants are the four
        /// axis directions. The 2015 Steam Controller is the interesting one.
        /// SDL maps its LEFT trackpad to the D-pad and its RIGHT trackpad to
        /// the right thumbstick, and says so in the driver ("the left pad is
        /// normally mapped to D-Pad", "the right pad is normally mapped to
        /// right thumbstick", SDL_hidapi_steam.c 1723 and 1743, with RIGHTX
        /// and RIGHTY reading sRightPadX/Y at 1636-1637). Valve molds a D-pad
        /// cross into that left pad and names the solid
        /// TrackPadCoverDirectional. So those two pads carry directions.</para>
        ///
        /// <para>A surface that is ALSO in <see cref="ClickMap"/> splits by
        /// radius: the outer half reads as a direction, the middle stays the
        /// click. A surface that is only here is directions edge to
        /// edge.</para></summary>
        public readonly Dictionary<Model3DGroup, string[]> QuadrantMap = new();

        // ─────────────────────────────────────────────
        //  Materials
        // ─────────────────────────────────────────────

        public Dictionary<Model3DGroup, Material> DefaultMaterials = new();
        public Dictionary<Model3DGroup, Material> HighlightMaterials = new();

        // ─────────────────────────────────────────────
        //  Common geometry groups
        // ─────────────────────────────────────────────

        public Model3DGroup model3DGroup = new();
        public string ModelName;
        private readonly string _resourceModelName;

        /// <summary>The look of the shell the model wears, or null. Held for
        /// as long as the model is, so that the next model in this shell
        /// finds it made.</summary>
        private readonly ShellLook _shell;

        /// <summary>The same look, for the live model that outlives this one
        /// (<see cref="LiveModel"/>).</summary>
        internal ShellLook WornLook => _shell;

        /// <summary>Stable family identity for model selection. Equals
        /// ModelName by default; appearance-variant models set ModelName
        /// to "{family}.{appearance}" and
        /// keep the family here so EnsureModel's identity check doesn't
        /// rebuild every tick.</summary>
        public string ModelFamily;

        /// <summary>Uniform scale to apply at the host ModelVisual3D level
        /// (the parent of model3DGroup AND the sibling finger-sphere
        /// visuals) so the model and its overlay visuals scale together.
        /// Default 1.0; subclasses override when their mesh authoring scale
        /// doesn't match the shared camera framing (DualSense's HC mesh is
        /// ~21 % larger than DS4's, for example). Setting this on
        /// model3DGroup.Transform alone breaks finger-sphere positioning
        /// because the sphere visuals are siblings of model3DGroup, not
        /// children — they don't pick up the same transform unless it's
        /// applied at the ModelVisual3D level.</summary>
        public virtual double ModelScale => 1.0;

        public Model3DGroup MainBody;
        public Model3DGroup LeftThumb, LeftThumbRing;
        public Model3DGroup RightThumb, RightThumbRing;
        public Model3DGroup LeftShoulderTrigger, RightShoulderTrigger;
        public Model3DGroup LeftMotor, RightMotor;

        /// <summary>Touchpad surface (null on models without a touchpad —
        /// only the DS4 mesh exposes one in v3). Set by the concrete subclass
        /// in its constructor; the
        /// 3D preview swaps its material to the accent color when
        /// <see cref="ViewModels.PadViewModel.TouchpadClickPressed"/> is
        /// true, and floats finger spheres just above its surface.</summary>
        public Model3DGroup Touchpad;

        /// <summary>The SECOND touch surface, on a pad that has two. Null on
        /// a one-pad model, where both fingers ride <see cref="Touchpad"/>.
        ///
        /// <para>Every Valve pad has two, and the split is the one the frame
        /// packers already use: finger 0 is the LEFT pad, finger 1 the
        /// right. A one-pad model keeps reporting two fingers on the one
        /// surface, which is what a DualSense does.</para></summary>
        public Model3DGroup TouchpadRight;

        /// <summary>A pad's touchable face: where it sits, which way it
        /// faces, and how far it runs across and up ITS OWN plane.
        ///
        /// <para>An axis-aligned bounding box cannot describe one. Every
        /// Valve pad is canted: the 2026's faces 15 degrees off the
        /// controller's own front and the 2015's 19, so a point placed on
        /// the box lands beside the pad rather than on it, and the box's
        /// corners reach past the pad's outline entirely.</para></summary>
        public readonly struct TouchSurface
        {
            public readonly Point3D Center;
            public readonly Vector3D Normal, AxisU, AxisV;
            public readonly double ExtentU, ExtentV;

            /// <summary>The pad's radius when it is ROUND, else zero.
            ///
            /// <para>The 2015 Steam Controller's pads are circles: their
            /// outlines fill 0.786 of their own bounding square against the
            /// 0.785 a circle gives, with a radius steady to a twentieth of
            /// a millimeter. The 2026's and the Deck's are rounded squares
            /// at 0.975 and 0.983.</para></summary>
            public readonly double Radius;

            public TouchSurface(Point3D center, Vector3D normal, Vector3D u, Vector3D v,
                double extentU, double extentV, double radius)
            {
                Center = center; Normal = normal; AxisU = u; AxisV = v;
                ExtentU = extentU; ExtentV = extentV; Radius = radius;
            }

            public bool IsEmpty => ExtentU <= 0 || ExtentV <= 0;

            /// <summary>The point at normalized (u, v), lifted off the face
            /// along its normal. u runs left to right and v top to bottom,
            /// the convention the touch reports use.
            ///
            /// <para>On a ROUND pad the offset is held inside the circle. A
            /// touch report's two axes span a square, and the corners of
            /// that square are off a round pad: a finger cannot be there.
            /// Real readings sit inside the circle and pass through
            /// untouched, so this only pins the impossible ones to the
            /// rim.</para></summary>
            public Point3D At(double u, double v, double lift)
            {
                double du = (u - 0.5) * ExtentU;
                double dv = (0.5 - v) * ExtentV;

                if (Radius > 0)
                {
                    double away = Math.Sqrt(du * du + dv * dv);
                    if (away > Radius && away > 1e-9)
                    {
                        double scale = Radius / away;
                        du *= scale;
                        dv *= scale;
                    }
                }

                return Center + AxisU * du + AxisV * dv + Normal * lift;
            }
        }

        private TouchSurface? _touchSurface0, _touchSurface1;

        /// <summary>The parts whose front faces make up each pad. One mesh
        /// on nearly every model; the 2015 Steam Controller overrides these
        /// because each of its pads is four direction quarters around a
        /// center disc, and the disc alone is 40% of the pad.</summary>
        public virtual Model3DGroup[] TouchParts0
            => Touchpad == null ? System.Array.Empty<Model3DGroup>() : new[] { Touchpad };
        public virtual Model3DGroup[] TouchParts1
            => (TouchpadRight ?? Touchpad) == null
                ? System.Array.Empty<Model3DGroup>() : new[] { TouchpadRight ?? Touchpad };

        public TouchSurface TouchpadSurface0
            => _touchSurface0 ??= MeasureTouchSurface(TouchParts0);
        public TouchSurface TouchpadSurface1
            => _touchSurface1 ??= MeasureTouchSurface(TouchParts1);

        /// <summary>Fits a pad's front face from its geometry.
        ///
        /// <para>Take the outward-facing triangles for a rough normal, keep
        /// the ones lying within 5 mm of the frontmost point along it, and
        /// re-fit. That 5 mm is what separates a face from its mounting: the
        /// 2026's pad mesh runs 38 mm deep and its front face is a 3 mm
        /// slab carrying 1775 of the 1800 outward-facing triangles, with the
        /// boss more than 20 mm behind. All three Valve faces come out flat
        /// to half a millimeter, so a plane is the whole story.</para>
        ///
        /// <para>The in-plane axes are fitted: they are the edges of the
        /// pad's minimum-area enclosing rectangle, so a pad rotated within
        /// its own plane keeps its own edges. They are then swapped and
        /// flipped as needed so U points to the controller's right and V to
        /// its top.</para></summary>
        protected static TouchSurface MeasureTouchSurface(Model3DGroup[] parts)
        {
            if (parts == null || parts.Length == 0) return default;

            var pts = new System.Collections.Generic.List<Point3D>();
            var tris = new System.Collections.Generic.List<(Point3D A, Point3D B, Point3D C)>();
            foreach (var g in parts)
            {
                if (g == null) continue;
                foreach (var child in g.Children)
                {
                    if (child is not GeometryModel3D geo || geo.Geometry is not MeshGeometry3D mesh)
                        continue;
                    var pos = mesh.Positions;
                    var idx = mesh.TriangleIndices;
                    for (int i = 0; i + 2 < idx.Count; i += 3)
                        tris.Add((pos[idx[i]], pos[idx[i + 1]], pos[idx[i + 2]]));
                }
            }
            if (tris.Count == 0) return default;

            static Vector3D FaceNormal(in (Point3D A, Point3D B, Point3D C) t, out double area)
            {
                var n = Vector3D.CrossProduct(t.B - t.A, t.C - t.A);
                double len = n.Length;
                area = len / 2.0;
                if (len < 1e-12) return new Vector3D(0, 0, 0);
                n /= len;
                return n;
            }

            // Rough outward normal: -Y is out of the controller's face.
            var rough = new Vector3D(0, 0, 0);
            foreach (var tri in tris)
            {
                var n = FaceNormal(tri, out double area);
                if (n.Y < -0.5) rough += n * area;
            }
            if (rough.Length < 1e-9) return default;
            rough.Normalize();

            double front = double.MinValue;
            foreach (var tri in tris)
            {
                var n = FaceNormal(tri, out _);
                if (Vector3D.DotProduct(n, rough) <= 0.5) continue;
                var c = ((Vector3D)tri.A + (Vector3D)tri.B + (Vector3D)tri.C) / 3.0;
                front = Math.Max(front, Vector3D.DotProduct(c, rough));
            }
            if (front == double.MinValue) return default;

            var normal = new Vector3D(0, 0, 0);
            foreach (var tri in tris)
            {
                var n = FaceNormal(tri, out double area);
                if (Vector3D.DotProduct(n, rough) <= 0.5) continue;
                var c = ((Vector3D)tri.A + (Vector3D)tri.B + (Vector3D)tri.C) / 3.0;
                if (Vector3D.DotProduct(c, rough) < front - 5.0) continue;
                normal += n * area;
                pts.Add(tri.A); pts.Add(tri.B); pts.Add(tri.C);
            }
            if (pts.Count == 0 || normal.Length < 1e-9) return default;
            normal.Normalize();

            // A provisional in-plane basis, only to get the points into 2D.
            var baseU = Vector3D.CrossProduct(new Vector3D(0, 0, 1), normal);
            if (baseU.Length < 1e-9) return default;
            baseU.Normalize();
            var baseV = Vector3D.CrossProduct(normal, baseU);
            baseV.Normalize();

            var flat = new List<Point>(pts.Count);
            double n1 = double.MinValue;
            foreach (var p in pts)
            {
                var q = (Vector3D)p;
                flat.Add(new Point(Vector3D.DotProduct(q, baseU), Vector3D.DotProduct(q, baseV)));
                n1 = Math.Max(n1, Vector3D.DotProduct(q, normal));
            }

            // The pad's OWN rectangle, not one aligned to the controller.
            // The 2026's pads are rotated 10.2 degrees within their plane, so
            // an axis-aligned box around one is 18% larger than the pad and
            // its edge midpoints fall outside the outline, which is what put
            // the finger dot past the pad's edge. The minimum-area enclosing
            // rectangle recovers the pad's own edges; on a pad that is not
            // rotated, like the Deck's, it returns the axis-aligned one.
            if (!MinAreaRect(flat, out var dirU, out double halfU, out double halfV,
                             out double midU, out double midV))
                return default;

            // Round or not, measured the same way the rectangle was: the
            // hull's area against the rectangle's. A circle fills 0.785 of
            // its bounding square and a rounded square about 0.98, so the
            // two are never in doubt. The 2015 Steam Controller's pads come
            // out at 0.786.
            //
            // Computed HERE, in the rectangle's own frame and before the
            // axes below are swapped or flipped. Reading it afterwards mixes
            // frames, and mixing them read this pad's radius 11% long, which
            // is enough to push the finger dot off the rim.
            double radius = 0;
            var hull = ConvexHull(flat);
            if (hull.Count >= 3)
            {
                double hullArea = 0;
                for (int i = 0; i < hull.Count; i++)
                {
                    var a = hull[i];
                    var b2 = hull[(i + 1) % hull.Count];
                    hullArea += a.X * b2.Y - b2.X * a.Y;
                }
                hullArea = Math.Abs(hullArea) / 2;
                double rectArea = halfU * 2 * halfV * 2;
                if (rectArea > 0 && hullArea / rectArea < 0.85)
                {
                    double sum = 0;
                    foreach (var q in hull)
                    {
                        double du = q.X * dirU.X + q.Y * dirU.Y - midU;
                        double dv = q.X * -dirU.Y + q.Y * dirU.X - midV;
                        sum += Math.Sqrt(du * du + dv * dv);
                    }
                    radius = sum / hull.Count;
                }
            }

            var axisU = baseU * dirU.X + baseV * dirU.Y;
            var axisV = baseU * -dirU.Y + baseV * dirU.X;
            axisU.Normalize();
            axisV.Normalize();

            // U points to the controller's right and V to its top, whichever
            // way the fit came out, so a touch report's x = 0 is always the
            // pad's left edge.
            if (Math.Abs(axisU.X) < Math.Abs(axisV.X))
            {
                (axisU, axisV) = (axisV, axisU);
                (halfU, halfV) = (halfV, halfU);
                (midU, midV) = (midV, midU);
            }
            if (axisU.X < 0) { axisU = -axisU; midU = -midU; }
            if (axisV.Z < 0) { axisV = -axisV; midV = -midV; }

            var center = (Point3D)(axisU * midU + axisV * midV + normal * n1);

            return new TouchSurface(center, normal, axisU, axisV, halfU * 2, halfV * 2, radius);
        }

        /// <summary>The smallest rectangle enclosing a set of 2D points, by
        /// rotating calipers over the convex hull. A minimum-area rectangle
        /// always has a side flush with a hull edge, so trying each edge in
        /// turn finds it.</summary>
        private static bool MinAreaRect(List<Point> pts, out Vector dir,
            out double halfU, out double halfV, out double midU, out double midV)
        {
            dir = new Vector(1, 0);
            halfU = halfV = midU = midV = 0;

            var hull = ConvexHull(pts);
            if (hull.Count < 3) return false;

            double bestArea = double.MaxValue;
            for (int i = 0; i < hull.Count; i++)
            {
                var e = hull[(i + 1) % hull.Count] - hull[i];
                double len = e.Length;
                if (len < 1e-9) continue;
                var ax = e / len;
                var ay = new Vector(-ax.Y, ax.X);

                double u0 = double.MaxValue, u1 = double.MinValue;
                double v0 = double.MaxValue, v1 = double.MinValue;
                foreach (var p in hull)
                {
                    double u = p.X * ax.X + p.Y * ax.Y;
                    double v = p.X * ay.X + p.Y * ay.Y;
                    if (u < u0) u0 = u;
                    if (u > u1) u1 = u;
                    if (v < v0) v0 = v;
                    if (v > v1) v1 = v;
                }
                double area = (u1 - u0) * (v1 - v0);
                if (area >= bestArea) continue;

                bestArea = area;
                dir = ax;
                halfU = (u1 - u0) / 2;
                halfV = (v1 - v0) / 2;
                midU = (u0 + u1) / 2;
                midV = (v0 + v1) / 2;
            }
            return bestArea < double.MaxValue;
        }

        /// <summary>Monotone-chain convex hull, counter-clockwise.</summary>
        private static List<Point> ConvexHull(List<Point> pts)
        {
            var p = new List<Point>(pts);
            p.Sort((a, b) => a.X != b.X ? a.X.CompareTo(b.X) : a.Y.CompareTo(b.Y));
            if (p.Count < 3) return p;

            static double Cross(Point o, Point a, Point b)
                => (a.X - o.X) * (b.Y - o.Y) - (a.Y - o.Y) * (b.X - o.X);

            var hull = new List<Point>();
            for (int pass = 0; pass < 2; pass++)
            {
                int start = hull.Count;
                var seq = pass == 0 ? p : Enumerable.Reverse(p);
                foreach (var q in seq)
                {
                    while (hull.Count >= start + 2
                        && Cross(hull[hull.Count - 2], hull[hull.Count - 1], q) <= 0)
                        hull.RemoveAt(hull.Count - 1);
                    hull.Add(q);
                }
                hull.RemoveAt(hull.Count - 1);
            }
            return hull;
        }

        /// <summary>Per-model fractional insets that crop the Touchpad mesh
        /// bounds down to the actual touch-sensitive surface for finger-sphere
        /// positioning. Defaults match the DS4 Screen.obj. Subclasses override
        /// when their Touchpad mesh extends beyond the real touchable area
        /// (e.g. DualSense's Touchpad mesh includes the surrounding front-face
        /// surface and is wider + taller than the real touchpad).</summary>
        public virtual double TouchpadXInsetFrac => 0.03;
        public virtual double TouchpadZTopInsetFrac => 0.12;
        public virtual double TouchpadZBottomInsetFrac => 0.12;

        // ─────────────────────────────────────────────
        //  Rotation parameters
        // ─────────────────────────────────────────────

        public Vector3D JoystickRotationPointCenterLeftMillimeter;
        public Vector3D JoystickRotationPointCenterRightMillimeter;
        public float JoystickMaxAngleDeg;

        public Vector3D ShoulderTriggerRotationPointCenterLeftMillimeter;
        public Vector3D ShoulderTriggerRotationPointCenterRightMillimeter;
        public float TriggerMaxAngleDeg;

        // ─────────────────────────────────────────────
        //  OBJ file → PadSetting mapping
        // ─────────────────────────────────────────────

        /// <summary>
        /// Maps HC .obj filenames to PadSetting property names.
        /// HC uses ButtonFlags enum names as filenames; PadForge uses
        /// PadSetting property names for the recording system.
        /// </summary>
        protected static readonly Dictionary<string, string> ButtonFileMap = new()
        {
            { "B1.obj", "ButtonA" },
            { "B2.obj", "ButtonB" },
            { "B3.obj", "ButtonX" },
            { "B4.obj", "ButtonY" },
            { "L1.obj", "LeftShoulder" },
            { "R1.obj", "RightShoulder" },
            { "Back.obj", "ButtonBack" },
            { "Start.obj", "ButtonStart" },
            { "Special.obj", "ButtonGuide" },
            { "DPadUp.obj", "DPadUp" },
            { "DPadDown.obj", "DPadDown" },
            { "DPadLeft.obj", "DPadLeft" },
            { "DPadRight.obj", "DPadRight" },
            { "LeftStickClick.obj", "LeftThumbButton" },
            { "RightStickClick.obj", "RightThumbButton" },
        };

        // ─────────────────────────────────────────────
        //  Constructor
        // ─────────────────────────────────────────────

        /// <param name="resourceModelName">An explicit shared asset set for
        /// skins that keep an existing model's geometry and controls.</param>
        /// <param name="shell">The look of a shell, whose pictures stand in
        /// for the ones in the model's folder, or null.</param>
        protected ControllerModelBase(string modelName, string resourceModelName = null, ShellLook shell = null)
        {
            _shell = shell;
            ModelName = modelName;
            _resourceModelName = resourceModelName ?? modelName;
            int dot = modelName.IndexOf('.');
            ModelFamily = dot > 0 ? modelName.Substring(0, dot) : modelName;

            // Load common geometry. Only the body is mandatory. Every other
            // part here is optional for the same reason the button table
            // below is: a pad that does not have the control does not ship
            // the mesh. The 2015 Steam Controller has one stick and no
            // separate ring solid (the bezel is a hole in the case, not a
            // part), so demanding all seven would have meant shipping empty
            // meshes to satisfy the loader.
            MainBody = LoadModel("MainBody.obj");
            LeftThumbRing = TryLoadModel("Joystick-Left-Ring.obj");
            RightThumbRing = TryLoadModel("Joystick-Right-Ring.obj");
            LeftMotor = TryLoadModel("MotorLeft.obj");
            RightMotor = TryLoadModel("MotorRight.obj");
            LeftShoulderTrigger = TryLoadModel("Shoulder-Left-Trigger.obj");
            RightShoulderTrigger = TryLoadModel("Shoulder-Right-Trigger.obj");

            // Stick rings get quadrant-based X/Y detection in ControllerModelView.
            // Not in ClickMap; the view checks IsStickRing() and uses hit position.
            if (LeftShoulderTrigger != null)
                ClickMap[LeftShoulderTrigger] = "LeftTrigger";
            if (RightShoulderTrigger != null)
                ClickMap[RightShoulderTrigger] = "RightTrigger";

            // Load button meshes.
            foreach (var (filename, padSetting) in ButtonFileMap)
            {
                var group = TryLoadModel(filename);
                if (group == null)
                    continue;

                RegisterButton(padSetting, group);
                model3DGroup.Children.Add(group);

                if (padSetting == "LeftThumbButton")
                    LeftThumb = group;
                if (padSetting == "RightThumbButton")
                    RightThumb = group;
            }

            // Each stick's cap carries its four axis directions by quadrant.
            // A pad with no separate cap solid falls back to its click mesh,
            // which then splits by radius, so every stick has a direction
            // target whatever its mesh split looks like.
            //
            // The cap is NOT part of the stick BUTTON's highlight. It used to
            // be, which meant pressing or hovering the click lit the entire
            // stick and the two controls a stick carries looked like one. The
            // Steam Deck showed it plainly, its cap and its collar being
            // separate solids, and that is where the owner called it.
            RegisterQuadrants(LeftThumbRing ?? LeftThumb,
                "LeftThumbAxisYNeg", "LeftThumbAxisY", "LeftThumbAxisXNeg", "LeftThumbAxisX");
            RegisterQuadrants(RightThumbRing ?? RightThumb,
                "RightThumbAxisYNeg", "RightThumbAxisY", "RightThumbAxisXNeg", "RightThumbAxisX");

            // Add non-button parts to scene, skipping the ones this pad
            // does not have.
            model3DGroup.Children.Add(MainBody);
            foreach (var part in new[] { LeftThumbRing, RightThumbRing, LeftMotor,
                                         RightMotor, LeftShoulderTrigger, RightShoulderTrigger })
                if (part != null)
                    model3DGroup.Children.Add(part);
        }

        // ─────────────────────────────────────────────
        //  Button registration
        // ─────────────────────────────────────────────

        /// <summary>Registers a surface whose quadrants are four targets,
        /// in up / down / left / right order. See <see cref="QuadrantMap"/>.</summary>
        protected void RegisterQuadrants(Model3DGroup group, string up, string down, string left, string right)
        {
            if (group == null) return;
            QuadrantMap[group] = new[] { up, down, left, right };
        }

        /// <summary>Registers a group whose whole surface IS one direction,
        /// the way a D-pad key is. It goes in <see cref="ClickMap"/> only:
        /// hover and click-to-record resolve through that, while
        /// <see cref="ButtonMap"/> drives the per-frame press glow and an
        /// axis direction has no pressed state to drive it with.</summary>
        protected void RegisterDirection(Model3DGroup group, string target)
        {
            if (group == null || string.IsNullOrEmpty(target)) return;
            ClickMap[group] = target;
        }

        protected void RegisterButton(string padSettingName, Model3DGroup group)
        {
            if (!ButtonMap.TryGetValue(padSettingName, out var list))
            {
                list = new List<Model3DGroup>();
                ButtonMap[padSettingName] = list;
            }
            list.Add(group);
            ClickMap[group] = padSettingName;
        }

        /// <summary>The buttons of this mesh that some presets drawn with it
        /// lack, by role: Share on the Xbox Series mesh. Listed whether or
        /// not this model wired them
        /// (<see cref="RegisterExtraButton"/>).</summary>
        public HashSet<string> ExtraControlRoles { get; } = new(StringComparer.Ordinal);

        /// <summary>A button some presets drawn with this mesh lack: listed
        /// in <see cref="ExtraControlRoles"/>, and wired as a button only for
        /// a preset that has it. The mesh is drawn either way.</summary>
        protected void RegisterExtraButton(string padSettingName, Model3DGroup group, bool wired)
        {
            ExtraControlRoles.Add(padSettingName);
            if (wired) RegisterButton(padSettingName, group);
        }

        /// <summary>Whether a preset drawn with a family's mesh has the mesh's
        /// extra controls (<see cref="ExtraControlRoles"/>): an Xbox Series
        /// preset has Share, and the Xbox One, Elite and Adaptive presets,
        /// which borrow its mesh, do not. The controller page wires them by
        /// this rule, and a Home card lights them by it.</summary>
        internal static bool HasExtraControls(string family, string profileId)
            => family == "XboxSeries" && profileId != null && profileId.StartsWith(
                "xbox-series-", StringComparison.OrdinalIgnoreCase);

        // ─────────────────────────────────────────────
        //  Highlight generation
        // ─────────────────────────────────────────────

        // The materials CreateAccentHighlight made. The DualSense's clear
        // plastic shares the touchpad's entry, so its material is among
        // them. A material a model makes itself (the DualSense's
        // MaterialTransparentFlat when the touchpad has no entry) is not.
        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Material, object> s_accentHighlights = new();
        private static readonly object AccentMark = new();

        /// <summary>Gives every highlight entry made from the accent a new
        /// one in the accent in force (#591): a look put on while the model
        /// shows lights hover, press and the Map All flash in its accent.
        /// An entry holding a material the model made itself stays. A part
        /// lit at that moment takes the new material too, so the view still
        /// knows it as its own.</summary>
        public void RetintAccentHighlights()
        {
            Material fresh = null;
            foreach (var group in new List<Model3DGroup>(HighlightMaterials.Keys))
            {
                Material old = HighlightMaterials[group];
                if (old == null || !s_accentHighlights.TryGetValue(old, out _)) continue;
                fresh ??= CreateAccentHighlight();
                HighlightMaterials[group] = fresh;
                foreach (var child in group.Children)
                {
                    if (child is not GeometryModel3D geometry) continue;
                    if (ReferenceEquals(geometry.Material, old)) geometry.Material = fresh;
                    if (ReferenceEquals(geometry.BackMaterial, old)) geometry.BackMaterial = fresh;
                }
            }
        }

        /// <summary>The accent material every glow in the preview is drawn
        /// with: hover, press, and the Map All flash all look one up in
        /// <see cref="HighlightMaterials"/>.</summary>
        protected static Material CreateAccentHighlight()
        {
            // Must stay a SOLID brush of its own: GradientHighlight lerps
            // its Color. It is made from the pinned accent Color.
            Brush accentBrush;
            try
            {
                accentBrush = Application.Current.Resources["SystemAccentColorPrimary"] is Color c
                    ? new SolidColorBrush(c)
                    : new SolidColorBrush(PadForge.Common.EmberTheme.Accent);
            }
            catch
            {
                accentBrush = new SolidColorBrush(PadForge.Common.EmberTheme.Accent);
            }

            var material = new DiffuseMaterial(accentBrush);
            s_accentHighlights.AddOrUpdate(material, AccentMark);
            return material;
        }

        /// <summary>
        /// Creates accent-colored highlight materials for all children.
        /// Uses the app's accent brush from WPF UI theme resources.
        /// </summary>
        protected virtual void DrawAccentHighlights()
        {
            var highlightMaterial = CreateAccentHighlight();
            // Type-checked rather than cast: a model that parks a bare
            // GeometryModel3D in the scene would otherwise take down its
            // own constructor here.
            foreach (var child in model3DGroup.Children)
                if (child is Model3DGroup group)
                    HighlightMaterials[group] = highlightMaterial;
        }

        /// <summary>Gives every interactive group a highlight material if it
        /// does not already have one, so nothing the user can hover, press
        /// or flash is left with no glow to look up. Existing entries are
        /// kept: a model that hand-tunes one (the DualSense's clear plastic)
        /// keeps its own.
        ///
        /// <para>This is a BACKSTOP, and it exists because the per-model
        /// call was forgettable and got forgotten. All three Valve models
        /// shipped without calling <see cref="DrawAccentHighlights"/>, so
        /// their HighlightMaterials were empty and not one button on the
        /// Steam Deck, the 2015 Steam Controller or the 2026 Steam
        /// Controller lit up on hover, on press, or while recording. The
        /// only thing that still worked was the stick-direction wedge,
        /// which draws its own overlay and looks nothing up.</para></summary>
        public void EnsureHighlightMaterials()
        {
            Material accent = null;
            Material Accent() => accent ??= CreateAccentHighlight();

            void Fill(Model3DGroup group)
            {
                if (group == null || HighlightMaterials.ContainsKey(group)) return;
                HighlightMaterials[group] = Accent();
            }

            foreach (var group in ClickMap.Keys)
                Fill(group);
            foreach (var list in ButtonMap.Values)
                foreach (var group in list)
                    Fill(group);
            Fill(LeftThumbRing);
            Fill(RightThumbRing);
            foreach (var child in model3DGroup.Children)
                if (child is Model3DGroup group)
                    Fill(group);
        }

        /// <summary>The appearances the family's model class ships as
        /// folders of its own, by id and by name. Nulls for a family of one
        /// look.</summary>
        private static (string[] Ids, string[] Names) OwnAppearances(string family) => family switch
        {
            "XboxSeries" => (ControllerModelXboxSeries.AppearanceIds, ControllerModelXboxSeries.AppearanceNames),
            "DualSense" => (ControllerModelDualSense.AppearanceIds, ControllerModelDualSense.AppearanceNames),
            "DS4" => (ControllerModelDS4.AppearanceIds, ControllerModelDS4.AppearanceNames),
            "DualSenseEdge" => (ControllerModelDualSenseEdge.AppearanceIds, ControllerModelDualSenseEdge.AppearanceNames),
            _ => (null, null),
        };

        /// <summary>Whether an appearance is one the family's model class
        /// ships, which a shell of the same id never replaces.</summary>
        internal static bool HasOwnAppearance(string family, string appearance)
            => OwnAppearances(family).Ids is { } ids && Array.IndexOf(ids, appearance) >= 0;

        /// <summary>The look a family has without a choice, by id and name.
        /// A family of one look has an id for it here, so that a list with
        /// shells in it can lead back to it.</summary>
        internal static (string Id, string Name) FirstAppearance(string family)
            => OwnAppearances(family) is { Ids: { Length: > 0 } ids, Names: { } names } ? (ids[0], names[0])
             : family switch
             {
                 "XBOX360" or "Xbox360" => ("Standard", "White"),
                 _ => ("Standard", "Black"),
             };

        /// <summary>Every appearance a family has inside PadForge, by id and
        /// by name: the model class' own, and after them the shells of the
        /// catalog. The user's own shells are not in it
        /// (<see cref="UserShells"/>). Nulls for a family of one look.
        /// Everything that lists or checks an appearance asks here: the
        /// page's picker, the stills of the Home and Profiles pages, and the
        /// assistant.</summary>
        internal static (string[] Ids, string[] Names) Appearances(string family)
        {
            if (family == null) return (null, null);
            lock (s_appearances)
                if (s_appearances.TryGetValue(family, out var known)) return known;
            var made = OwnAppearances(family);
            var shells = ShellCatalog.List(family);
            if (shells.Count > 0)
            {
                var first = FirstAppearance(family);
                var ids = new List<string>(made.Ids ?? new[] { first.Id });
                var names = new List<string>(made.Names ?? new[] { first.Name });
                foreach (var shell in shells)
                    if (!ids.Contains(shell.Id))
                    {
                        ids.Add(shell.Id);
                        names.Add(shell.Name);
                    }
                made = (ids.ToArray(), names.ToArray());
            }
            lock (s_appearances) return s_appearances.TryAdd(family, made) ? made : s_appearances[family];
        }

        private static readonly Dictionary<string, (string[] Ids, string[] Names)> s_appearances = new(StringComparer.Ordinal);

        /// <summary>The ONE construction path for a preview model, used by
        /// the viewport and by the tests that pin the interaction contract,
        /// so the two cannot drift. Ends in
        /// <see cref="EnsureHighlightMaterials"/>: a model reaching the
        /// viewport with no glow materials is the defect that path exists
        /// to make unrepeatable.</summary>
        public static ControllerModelBase Create(string family, string appearance, bool extraControls)
        {
            // A shell the model cannot wear leaves the family's first look.
            var shell = ShellLook.For(family, appearance);
            ControllerModelBase model = family switch
            {
                "DS3" => new ControllerModelDS3(shell),
                "DS4" => new ControllerModelDS4(appearance ?? "JetBlack", shell),
                "DualSense" => new ControllerModelDualSense(appearance ?? "White", shell),
                "DualSenseEdge" => new ControllerModelDualSenseEdge(shell),
                "SwitchPro" => new ControllerModelSwitchPro(shell),
                "Switch2Pro" => new ControllerModelSwitch2Pro(shell),
                "XboxSeries" => new ControllerModelXboxSeries(appearance ?? "Carbon", extraControls, shell),
                "SteamDeck" => new ControllerModelSteamDeck(shell),
                "SteamController" => new ControllerModelSteamController(shell),
                "SteamController2" => new ControllerModelSteamController2(shell),
                _ => new ControllerModelXbox360(shell),
            };
            if (shell != null) model.PaintParts(shell);
            model.EnsureHighlightMaterials();
            return model;
        }

        // ─────────────────────────────────────────────
        //  Embedded resource loading
        // ─────────────────────────────────────────────

        /// <summary>
        /// Loads a .obj mesh from embedded resources. Searches by suffix
        /// (.{ModelName}.{filename}) to handle MSBuild digit-prefix mangling.
        /// </summary>
        protected Model3DGroup LoadModel(string filename)
        {
            var group = TryLoadModel(filename);
            if (group == null)
                throw new FileNotFoundException(
                    $"Embedded 3D model not found: {ModelName}/{filename}");
            return group;
        }

        /// <summary>Give a material a specular highlight.
        /// DiffuseMaterial has no specular term, so a semi-transparent
        /// diffuse layer renders as a flat tint: the clear ABXY shells
        /// read as no shell at all, and the letters under them look
        /// printed straight onto the button. A Blinn-Phong highlight is
        /// what says "there is a glossy surface here". It is additive,
        /// so the tint underneath keeps its color.</summary>
        protected internal static Material AddGloss(Material baseMaterial, double intensity, double power)
        {
            if (baseMaterial == null) return null;
            var sheen = new SolidColorBrush(Colors.White) { Opacity = intensity };
            sheen.Freeze();
            var specular = new SpecularMaterial(sheen, power);
            specular.Freeze();
            var group = new MaterialGroup();
            group.Children.Add(baseMaterial);
            group.Children.Add(specular);
            group.Freeze();
            return group;
        }

        /// <summary>Loads an embedded texture by suffix (same digit-prefix
        /// mangling workaround as TryLoadModel) and wraps it in a frozen
        /// DiffuseMaterial. ViewportUnits MUST be Absolute for 3D meshes:
        /// the default RelativeToBoundingBox remaps the image onto each
        /// mesh's texcoord bounding box, so every part would render the
        /// whole atlas squeezed onto its own UV island. Decode from a
        /// MemoryStream that outlives BeginInit/EndInit. keepAlpha is for
        /// decal overlays; body atlases ship opaque. Falls back to flat
        /// gray if the resource is missing so the model still renders.</summary>
        protected Material LoadTexturedMaterial(string filename, double opacity = 1.0, string resourceModelName = null)
        {
            return TryLoadTexturedMaterial(filename, opacity, resourceModelName)
                ?? new DiffuseMaterial(new SolidColorBrush(
                       (Color)ColorConverter.ConvertFromString("#5C5D60")));
        }

        /// <summary>Atlases ship in whichever format suits the image: JPEG for
        /// the opaque ones, PNG for those carrying transparency, since JPEG has
        /// no alpha and costs more than PNG on a mostly empty decal. Callers name
        /// the atlas without caring which, so every candidate extension is tried
        /// against the same stem. Each candidate keeps the leading dot before the
        /// model name and the trailing dot before the extension, which is what
        /// stops "Body" from matching "MainBody".</summary>
        private static string[] TextureSuffixes(string modelName, string filename)
        {
            string stem = System.IO.Path.GetFileNameWithoutExtension(filename);
            return new[] { $".{modelName}.{stem}.jpg", $".{modelName}.{stem}.pngbr" };
        }

        /// <summary>
        /// Every embedded resource name, read once.
        ///
        /// <para>The manifest carries 721 packed assets plus everything else
        /// in the assembly, and the old code asked for the whole list again
        /// on every lookup. A colorway that borrows its meshes pays roughly
        /// thirty-two lookups, and the first scan is guaranteed to miss, so
        /// it paid for the full list twice per mesh.</para>
        /// </summary>
        private static string[] _resourceNames;

        private static string[] ResourceNames =>
            _resourceNames ??= Assembly.GetExecutingAssembly().GetManifestResourceNames();

        /// <summary>
        /// The first resource matching a suffix, trying the suffixes IN THE
        /// ORDER GIVEN.
        ///
        /// <para>Order is the point. The texture list puts .jpg ahead of
        /// .pngbr deliberately, and the old loop walked the RESOURCES and
        /// took whichever matched any suffix first, so the winner was
        /// manifest order. Nothing collides today, and a colorway that added
        /// a transparent PNG beside its JPEG would have picked whichever the
        /// manifest happened to list first.</para>
        /// </summary>
        private static string FindResource(string[] suffixes)
        {
            foreach (var suffix in suffixes)
                foreach (var name in ResourceNames)
                    if (EndsWithAny(name, new[] { suffix }))
                        return name;
            return null;
        }

        /// <summary>Whether a resource name ends with any of these suffixes.
        /// The suffixes keep their leading dot, which is what stops "Body"
        /// from matching "MainBody", and the atlas guard tests reach in here
        /// to pin exactly that.</summary>
        private static bool EndsWithAny(string name, string[] suffixes)
        {
            foreach (var s in suffixes)
                if (name.EndsWith(s, StringComparison.OrdinalIgnoreCase))
                    return true;
            return false;
        }

        /// <summary>As LoadTexturedMaterial, but returns null when the
        /// embedded resource does not exist (appearance folders may omit
        /// an atlas, e.g. a colorway whose trim merged into the body).</summary>
        protected Material TryLoadTexturedMaterial(string filename, double opacity = 1.0, string resourceModelName = null)
        {
            if (_shell != null && resourceModelName == null && opacity == 1.0
                && _shell.For(Path.GetFileNameWithoutExtension(filename)) is { } painted)
                return painted;
            try
            {
                var suffixes = TextureSuffixes(resourceModelName ?? _resourceModelName, filename);
                string name = FindResource(suffixes);
                if (name != null)
                {
                    lock (s_texturesGate)
                    {
                        if (s_textures.TryGetValue((name, opacity), out var held) && held.TryGetTarget(out var cached))
                            return cached;
                    }
                    var bmp = DecodeResource(name, System.Windows.Media.Imaging.BitmapCreateOptions.None);
                    if (bmp == null) return null;
                    var brush = new ImageBrush(bmp)
                    {
                        TileMode = TileMode.None,
                        Stretch = Stretch.Fill,
                        ViewportUnits = BrushMappingMode.Absolute,
                        Viewport = new Rect(0, 0, 1, 1),
                        Opacity = opacity,
                    };
                    brush.Freeze();
                    var mat = new DiffuseMaterial(brush);
                    mat.Freeze();
                    return KeepFirst(s_textures, s_texturesGate, (name, opacity), (Material)mat);
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine(
                    $"[{GetType().Name}] Texture load failed for {filename}: {ex.Message}");
            }
            return null;
        }

        /// <summary>An embedded picture, decoded and frozen, or null when it
        /// is not there.</summary>
        private static System.Windows.Media.Imaging.BitmapImage DecodeResource(string name, System.Windows.Media.Imaging.BitmapCreateOptions options)
        {
            using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(name);
            if (stream == null) return null;
            var ms = new MemoryStream();
            if (name.EndsWith(".pngbr", StringComparison.OrdinalIgnoreCase))
            {
                // A PNG whose pixels are stored rather than deflated,
                // then packed. Unpacking gives back an ordinary PNG,
                // which is all the decoder ever sees.
                using var brotli = new System.IO.Compression.BrotliStream(
                    stream, System.IO.Compression.CompressionMode.Decompress);
                var head = new byte[33];
                brotli.ReadExactly(head);
                ms.Capacity = UnpackedSize(head);
                ms.Write(head);
                brotli.CopyTo(ms);
            }
            else
            {
                stream.CopyTo(ms);
            }
            ms.Position = 0;
            var bmp = new System.Windows.Media.Imaging.BitmapImage();
            bmp.BeginInit();
            bmp.CreateOptions = options;
            bmp.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
            bmp.StreamSource = ms;
            bmp.EndInit();
            bmp.Freeze();
            // OnLoad decodes everything at EndInit, so the buffer has
            // no reader left. The frozen bitmap still holds the stream
            // as its StreamSource, and a disposed MemoryStream keeps
            // its buffer, so the buffer is swapped for an empty one
            // first. Since the atlases are STORED rather than
            // deflated, that buffer is the expanded image: about 21 MB
            // per Xbox Series model and 33 MB for Starfield, on the
            // large object heap, for as long as the model lived.
            ms.SetLength(0);
            ms.Capacity = 0;
            ms.Dispose();
            return bmp;
        }

        /// <summary>The room a PNG with stored pixels takes, by its first 33
        /// bytes: its rows, each with the byte of its filter, and a little
        /// for the blocks they are cut into. A buffer that doubled as it
        /// filled took four times that, 64 MB for an atlas of 17
        /// MB.</summary>
        internal static int UnpackedSize(ReadOnlySpan<byte> head)
        {
            int width = System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(head[16..]);
            int height = System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(head[20..]);
            int channels = head[25] switch { 2 => 3, 4 => 2, 6 => 4, _ => 1 };
            long rows = (1 + ((long)width * channels * head[24] + 7) / 8) * height;
            return (int)Math.Min(rows + rows / 128 + 4096, int.MaxValue / 2);
        }

        /// <summary>A picture from a model's folder in the pixel format its
        /// file has, or null when there is none of that name. A map of one
        /// byte a texel so comes back as one byte a texel.</summary>
        internal static System.Windows.Media.Imaging.BitmapSource Picture(string modelName, string stem)
            => FindResource(TextureSuffixes(modelName, stem + ".png")) is { } name
                ? DecodeResource(name, System.Windows.Media.Imaging.BitmapCreateOptions.PreservePixelFormat) : null;

        /// <summary>The names of the meshes in a model's folder, without
        /// their ending, in no order.</summary>
        internal static IReadOnlyList<string> MeshNames(string modelName)
        {
            string folder = $"3DModels.{modelName}.";
            const string ending = ".objbr";
            var names = new List<string>();
            foreach (string name in ResourceNames)
            {
                int at = name.IndexOf(folder, StringComparison.OrdinalIgnoreCase);
                if (at < 0 || !name.EndsWith(ending, StringComparison.OrdinalIgnoreCase)) continue;
                string stem = name.Substring(at + folder.Length, name.Length - at - folder.Length - ending.Length);
                // A dot in what is left is a folder below this one.
                if (!stem.Contains('.')) names.Add(stem);
            }
            return names;
        }

        /// <summary>The meshes of one file in a model's folder, or null when
        /// there is none of that name.</summary>
        internal static Model3DGroup MeshesOf(string modelName, string part) => TryLoadModelFrom(modelName, part + ".obj");

        /// <summary>Each texture as a frozen material, decoded once while any
        /// model uses it: a model holds its materials, so the weak reference
        /// holds as long as one does. Every model decoded every one of its
        /// atlases again, about 90 MB of buffers a model at launch for the
        /// controller's page and as much for a Home card's still (measured
        /// 2026-11-16).</summary>
        private static readonly Dictionary<(string Name, double Opacity), WeakReference<Material>> s_textures = new();
        private static readonly object s_texturesGate = new();

        /// <summary>Rider decal geometries appended into moving groups.
        /// The view's graded glow masks its accent overlay by the rider's
        /// own texture alpha for these (a solid accent layer would paint
        /// the whole invisible plate as a filled rectangle).</summary>
        public readonly System.Collections.Generic.HashSet<GeometryModel3D> RiderDecals = new();

        /// <summary>Riders whose art fully covers their host's face (the
        /// Xbox guide emblem). The view highlights these by tinting the
        /// rider's own texels accent while the host keeps its default
        /// material, so only the glyph art glows. Non-covering riders
        /// hide during highlight instead.</summary>
        public readonly System.Collections.Generic.HashSet<GeometryModel3D> CoveringRiderDecals = new();


        /// <summary>Loads a decal mesh and appends its geometry INTO the
        /// host group so it moves with the host (trigger labels, stick-cap
        /// knurl art). Call after the host's material pass; the rider keeps
        /// its own decal material. Missing file is a no-op so colorways
        /// without a given rider stay valid.</summary>
        protected void AttachRiderDecal(Model3DGroup host, string filename, Material material, bool covering = false)
        {
            if (_shell != null && ShellRegions.LeavesOut(_shell.Shell, RegionOfPart(_shell.Shell.Family, Path.GetFileNameWithoutExtension(filename)))) return;
            var rider = TryLoadModel(filename);
            if (rider == null) return;
            var geos = new System.Collections.Generic.List<GeometryModel3D>();
            foreach (var child in rider.Children)
                if (child is GeometryModel3D geo)
                    geos.Add(geo);
            rider.Children.Clear();
            // A sign with a color of its own takes the shell's. One that
            // reads the signs' picture has it already: the picture is the
            // shell's (ShellLook).
            if (_shell != null && material is DiffuseMaterial { Brush: SolidColorBrush }
                && ShellRegions.ColorOf(_shell.Shell, RegionOfPart(_shell.Shell.Family, Path.GetFileNameWithoutExtension(filename))) is { } given)
                material = Recolored(material, given);
            foreach (var geo in geos)
            {
                geo.Material = material;
                geo.BackMaterial = material;
                host.Children.Add(geo);
                RiderDecals.Add(geo);
                if (covering)
                    CoveringRiderDecals.Add(geo);
            }
            // A clear texel writes its depth like any other, so what is drawn
            // after it does not show behind it. A sheet with such texels
            // stands a little past the edge of its host: between a bumper and
            // the trigger behind it the ground showed as light dots. The host
            // is drawn after every part before it, and the bumpers, which
            // stand before the triggers, come after them in every model.
            if (material is DiffuseMaterial { Brush: ImageBrush } && model3DGroup.Children.Remove(host))
                model3DGroup.Children.Add(host);
        }

        /// <summary>Give a part its resting color AND register it as that
        /// part's default, which is what the preview restores to after a
        /// press, a hover or a Map All flash.
        ///
        /// <para>Both halves are required. A model that only sets geometry
        /// materials still renders in the loader's own default the moment
        /// anything restores a group, and a model that sets neither renders
        /// in it from the start: HelixToolkit's ObjReader hands back a
        /// yellow default when the OBJ names no material, which is what
        /// every Valve model did until this existed.</para></summary>
        protected void Paint(Model3DGroup group, Material material)
        {
            if (group == null || material == null) return;
            ApplyMaterial(group, material);
            DefaultMaterials[group] = material;
        }

        /// <summary>The region of a part that has a color of its own instead
        /// of an atlas, by the name of its file. The first that fits counts,
        /// and a star stands for any ending. A letter is the mark on a face
        /// button, a part above the button's own.</summary>
        private static readonly (string Part, string Region)[] s_partRegions =
        {
            ("B1-Symbol", ShellRegions.LetterA), ("B2-Symbol", ShellRegions.LetterB),
            ("B3-Symbol", ShellRegions.LetterX), ("B4-Symbol", ShellRegions.LetterY),
            ("DPadUp-Symbol", ShellRegions.Arrows), ("DPadDown-Symbol", ShellRegions.Arrows),
            ("DPadLeft-Symbol", ShellRegions.Arrows), ("DPadRight-Symbol", ShellRegions.Arrows),
            ("L1-Symbol", ShellRegions.Signs), ("R1-Symbol", ShellRegions.Signs), ("L4-Symbol", ShellRegions.Signs),
            ("L5-Symbol", ShellRegions.Signs), ("R4-Symbol", ShellRegions.Signs), ("R5-Symbol", ShellRegions.Signs),
            ("Shoulder-Left-Trigger-Symbol", ShellRegions.Signs), ("Shoulder-Right-Trigger-Symbol", ShellRegions.Signs),
            ("ShellSigns", ShellRegions.Signs), ("ThreeDotsIcon", ShellRegions.Signs),
            ("SonyLogo", ShellRegions.Signs), ("Words", ShellRegions.Signs), ("Decal-Back", ShellRegions.BackSigns), ("BackPrint", ShellRegions.BackSigns),
            ("Logo", ShellRegions.Mark), ("SteamLogo", ShellRegions.Mark),
            ("B1", ShellRegions.Buttons), ("B2", ShellRegions.Buttons), ("B3", ShellRegions.Buttons), ("B4", ShellRegions.Buttons),
            ("B1Button", ShellRegions.Buttons), ("B2Button", ShellRegions.Buttons), ("B3Button", ShellRegions.Buttons), ("B4Button", ShellRegions.Buttons),
            ("DPad*", ShellRegions.DPad), ("Joystick-*", ShellRegions.Sticks), ("LeftStickClick", ShellRegions.Sticks), ("RightStickClick", ShellRegions.Sticks),
            ("LeftStickTouch", ShellRegions.Sticks), ("RightStickTouch", ShellRegions.Sticks),
            ("L1", ShellRegions.Bumpers), ("R1", ShellRegions.Bumpers), ("L4", ShellRegions.Bumpers), ("L5", ShellRegions.Bumpers),
            ("R4", ShellRegions.Bumpers), ("R5", ShellRegions.Bumpers), ("Shoulder-*", ShellRegions.Triggers),
            ("LeftPad*", ShellRegions.Touchpad), ("RightPad*", ShellRegions.Touchpad),
            ("BackIcon", ShellRegions.Signs), ("StartIcon", ShellRegions.Signs), ("SteamText", ShellRegions.Signs),
            ("Back", ShellRegions.Small), ("Start", ShellRegions.Small), ("OEM1", ShellRegions.Small), ("PowerButton", ShellRegions.Small),
            ("VolumeUp", ShellRegions.Small), ("VolumeDown", ShellRegions.Small),
            ("SpecialRing", ShellRegions.Rings), ("SpecialIcon", ShellRegions.Guide), ("Special", ShellRegions.Guide),
            // The X of the Xbox 360's guide button, and the quarter of its
            // ring that is lit. Some special editions shine in blue.
            ("SpecialLED", ShellRegions.Mark), ("SpecialRingLit", ShellRegions.LightStrip),
            (ShellAtlasMap.GlossyField, ShellRegions.Shell), ("MainBody-Charger", ShellRegions.Middle), ("LeftGrip", ShellRegions.Back), ("RightGrip", ShellRegions.Back),
            ("LeftShoulderBottom", ShellRegions.Back), ("RightShoulderBottom", ShellRegions.Back),
        };

        /// <summary>The region of a part with a color of its own, or 0 for a
        /// part a shell leaves alone: a gap, a seam, a lit light, the
        /// screen.</summary>
        internal static int RegionOfPart(string family, string part)
        {
            // The three dots are a key of their own on the 2026 Steam
            // Controller and a sign on the key of the Steam Deck. The guide
            // button's icon is the maker's sign on the 2026 controller and
            // the DualShock 3, and on the first Steam Controller the disc
            // below that sign. The first one's left pad carries the
            // directions.
            if (part == "ThreeDots") return ShellRegions.IndexOf(family == "SteamDeck" ? ShellRegions.Signs : ShellRegions.Small);
            if (part == "SpecialIcon" && (family == "SteamController2" || family == "DS3")) return ShellRegions.IndexOf(ShellRegions.Mark);
            if (family == "SteamController" && part.StartsWith("DPad", StringComparison.Ordinal)) return ShellRegions.IndexOf(ShellRegions.Touchpad);
            // The letters go by place, and Nintendo has A on the right, B
            // below, X on top and Y on the left.
            if (family is "SwitchPro" or "Switch2Pro")
                switch (part)
                {
                    case "B1-Symbol": return ShellRegions.IndexOf(ShellRegions.LetterB);
                    case "B2-Symbol": return ShellRegions.IndexOf(ShellRegions.LetterA);
                    case "B3-Symbol": return ShellRegions.IndexOf(ShellRegions.LetterY);
                    case "B4-Symbol": return ShellRegions.IndexOf(ShellRegions.LetterX);
                }
            foreach (var (name, region) in s_partRegions)
                if (name.EndsWith('*') ? part.StartsWith(name.Substring(0, name.Length - 1), StringComparison.Ordinal) : part == name)
                    return ShellRegions.IndexOf(region);
            return 0;
        }

        /// <summary>Paints the parts that have a color of their own in a
        /// shell's colors, after the class has painted the model: each part
        /// in the color of its region, or under the side picture that names
        /// the region. In a family without an atlas those are all of them,
        /// and the shell has the picture of its two halves. In a family with
        /// one they are the signs that are parts of their own. The signs
        /// inside a part's group keep what <see cref="AttachRiderDecal"/>
        /// gave them.</summary>
        private void PaintParts(ShellLook look)
        {
            var shell = look.Shell;
            var art = ShellAtlasMap.Of(shell.Family);
            // The file each part was read from, which the loader knows.
            var files = new Dictionary<Model3DGroup, string>();
            string folder = $"3DModels.{art.Folder}.";
            lock (s_parsedGate)
                foreach (var (name, held) in s_parsed)
                    if (name.IndexOf(folder, StringComparison.OrdinalIgnoreCase) is >= 0 and int at && held.TryGetTarget(out var file))
                        files[file] = Path.GetFileNameWithoutExtension(name.Substring(at + folder.Length));

            var linings = new Model3DGroup();
            var leftOut = new List<Model3D>();
            foreach (var child in model3DGroup.Children)
            {
                if (child is not Model3DGroup group || !s_parsedBy.TryGetValue(group, out var file) || !files.TryGetValue(file, out string part)
                    || !DefaultMaterials.TryGetValue(group, out var own)) continue;
                if (ShellRegions.LeavesOut(shell, RegionOfPart(shell.Family, part)))
                {
                    leftOut.Add(group);
                    continue;
                }
                // A part with a picture beside an atlas has the atlas, which
                // is the shell's already, or a print of its own.
                var plain = PlainColorOf(own);
                if (plain == null && art.Body != null) continue;
                Color color = plain ?? art.Own;
                int region = RegionOfPart(shell.Family, part);
                var given = ShellRegions.ColorOf(shell, region);
                if (art.Body == null)
                {
                    bool isNamed = given != null || ShellComposer.LiesOn(shell.Front, region) || ShellComposer.LiesOn(shell.Back, region);
                    // Through the gaps of the back one looks at the rear of
                    // the touchpads, which stays as dark as it was.
                    if (isNamed && region == ShellRegions.IndexOfTouchpad) AddLinings(linings, group, own);
                    // The glossy field of the first Steam Controller stays
                    // as it is until the shell says what lies there.
                    bool isCase = art.IsCase(part) && (part != ShellAtlasMap.GlossyField || isNamed);
                    // What one sees through, as a clear cap, takes no
                    // picture, and the back's small parts keep its color.
                    bool canLie = color.A == 255 && (region != ShellRegions.IndexOfBack || art.Rear != null && Array.IndexOf(art.Rear, part) >= 0);
                    var halves = isCase ? look.Halves : canLie ? look.On(region, color) : default;
                    if (halves.Material != null)
                    {
                        LayHalves(group, ShellAtlasMap.FrameOf(shell.Family), 0.5 / halves.Width);
                        PaintBelowSigns(group, halves.Material, isCase ? look.Inside : null);
                        continue;
                    }
                }
                if (given is not { } wanted) continue;
                var painted = Recolored(own, wanted);
                // A part that shines by itself, as a clear cap does, is not
                // given a second highlight, and a sign beside an atlas
                // shines as little as one in it.
                PaintBelowSigns(group, own is DiffuseMaterial && art.Body == null ? ShellLook.Shine(painted, shell.Gloss) : painted);
            }
            if (linings.Children.Count > 0) model3DGroup.Children.Add(linings);
            foreach (var sign in leftOut) model3DGroup.Children.Remove(sign);

            void PaintBelowSigns(Model3DGroup group, Material material, Material inside = null)
            {
                foreach (var child in group.Children)
                    if (child is GeometryModel3D geo && !RiderDecals.Contains(geo))
                    {
                        geo.Material = material;
                        geo.BackMaterial = inside ?? material;
                    }
                DefaultMaterials[group] = material;
            }
        }

        /// <summary>Lays a sheet close behind a part, in the material the
        /// part had before a shell painted it: the part's own ground that
        /// looks to the back, or all of it for a part that is no more than a
        /// sheet. It is no part of the group, so a highlight and the touch
        /// surface do not know it.</summary>
        private void AddLinings(Model3DGroup linings, Model3DGroup group, Material own)
        {
            // How much of its direction a triangle has to look to the front or
            // the back, and how far behind its part the sheet lies, in
            // millimeters.
            const double clear = 0.35, behind = 0.3;
            foreach (var child in group.Children)
            {
                if (child is not GeometryModel3D { Geometry: MeshGeometry3D mesh } geometry || RiderDecals.Contains(geometry)) continue;
                var positions = new Point3D[mesh.Positions.Count];
                mesh.Positions.CopyTo(positions, 0);
                var indices = new int[mesh.TriangleIndices.Count];
                mesh.TriangleIndices.CopyTo(indices, 0);
                Int32Collection Looking(int way)
                {
                    var found = new Int32Collection();
                    for (int i = 0; i + 2 < indices.Length; i += 3)
                    {
                        Point3D a = positions[indices[i]];
                        var look = Vector3D.CrossProduct(positions[indices[i + 1]] - a, positions[indices[i + 2]] - a);
                        if (way * look.Y <= clear * look.Length) continue;
                        for (int k = 0; k < 3; k++) found.Add(indices[i + k]);
                    }
                    return found;
                }
                var rear = Looking(1);
                if (rear.Count == 0) rear = Looking(-1);
                for (int v = 0; v < positions.Length; v++) positions[v].Y += behind;
                var sheet = new MeshGeometry3D { Positions = new Point3DCollection(positions), Normals = mesh.Normals, TriangleIndices = rear };
                sheet.Freeze();
                linings.Children.Add(new GeometryModel3D(sheet, own) { BackMaterial = own, Transform = geometry.Transform });
            }
        }

        /// <summary>The color of a material without a picture, also below a
        /// highlight, or null for one with a picture.</summary>
        private static Color? PlainColorOf(Material material)
            => (material is MaterialGroup { Children: { Count: > 0 } layers } ? layers[0] : material)
                is DiffuseMaterial { Brush: SolidColorBrush brush } ? brush.Color : null;

        /// <summary>A material in another color. It stays as clear as it
        /// was, and a highlight over it stays.</summary>
        private static Material Recolored(Material own, Color color)
        {
            Material Plain(DiffuseMaterial layer)
            {
                var given = color;
                if (layer?.Brush is SolidColorBrush old) given.A = old.Color.A;
                var brush = new SolidColorBrush(given);
                brush.Freeze();
                var plain = new DiffuseMaterial(brush);
                plain.Freeze();
                return plain;
            }
            if (own is not MaterialGroup layers) return Plain(own as DiffuseMaterial);
            var made = new MaterialGroup();
            foreach (var layer in layers.Children) made.Children.Add(layer is DiffuseMaterial diffuse ? Plain(diffuse) : layer);
            made.Freeze();
            return made;
        }

        /// <summary>Gives a part the coordinates of a picture of its two
        /// halves. The meshes are shared with other models, so the group
        /// gets others. A sign inside the group keeps its mesh.</summary>
        private void LayHalves(Model3DGroup group, Rect3D frame, double inside)
        {
            foreach (var child in group.Children)
                if (child is GeometryModel3D { Geometry: MeshGeometry3D mesh } geometry && !RiderDecals.Contains(geometry))
                    geometry.Geometry = Laid(mesh, frame, inside);
        }

        /// <summary>Each mesh with the coordinates of a picture of two
        /// halves, by how far inside its half a corner stays, kept while the
        /// mesh is.</summary>
        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<MeshGeometry3D, Dictionary<double, WeakReference<MeshGeometry3D>>> s_laid = new();

        /// <summary>Makes the meshes of a family's shell for the picture of
        /// its two halves ahead of the model, on the thread that puts the
        /// look together. Whoever holds the result finds them made in
        /// <see cref="LayHalves"/>.</summary>
        internal static object LayShell(string family, int width)
        {
            var art = ShellAtlasMap.Of(family);
            var frame = ShellAtlasMap.FrameOf(family);
            var held = new List<object>();
            foreach (string part in MeshNames(art.Folder))
                if (art.IsCase(part) && MeshesOf(art.Folder, part) is { } group)
                {
                    // The file as it was read, which the model asks for next.
                    held.Add(s_parsedBy.TryGetValue(group, out var file) ? file : group);
                    foreach (var child in group.Children)
                        if (child is GeometryModel3D { Geometry: MeshGeometry3D mesh }) held.Add(Laid(mesh, frame, 0.5 / width));
                }
            return held;
        }

        /// <summary>A mesh with the coordinates of a picture of two halves: a
        /// triangle of the front lies in the left half, by its place in the
        /// frame, and one of the back in the right half, from right to left.
        /// Frozen, and made once for as long as something holds
        /// it.</summary>
        private static MeshGeometry3D Laid(MeshGeometry3D mesh, Rect3D frame, double inside)
        {
            var kept = s_laid.GetOrCreateValue(mesh);
            lock (kept)
            {
                if (kept.TryGetValue(inside, out var held) && held.TryGetTarget(out var known)) return known;
                var made = Lay(mesh, frame, inside);
                kept[inside] = new WeakReference<MeshGeometry3D>(made);
                return made;
            }
        }

        private static MeshGeometry3D Lay(MeshGeometry3D mesh, Rect3D frame, double inside)
        {
            // Plain arrays: a collection of WPF's checks its thread and its
            // state at every element.
            var positions = ToArray(mesh.Positions);
            var normals = mesh.Normals is { } given && given.Count == positions.Length ? ToArray(given) : null;
            var indices = ToArray(mesh.TriangleIndices);
            bool[] back = SidesOf(ref positions, ref normals, ref indices);

            // A corner that both halves use is there twice.
            var places = new List<Point3D>(positions.Length);
            var turned = new List<Vector3D>(positions.Length);
            var layout = new List<Point>(positions.Length);
            var corners = new int[indices.Length];
            var seen = new int[2 * positions.Length];
            for (int i = 0; i < indices.Length; i++)
            {
                int at = indices[i], side = back[i / 3] ? 1 : 0;
                int index = seen[2 * at + side] - 1;
                if (index < 0)
                {
                    index = places.Count;
                    seen[2 * at + side] = index + 1;
                    places.Add(positions[at]);
                    if (normals != null) turned.Add(normals[at]);
                    double across = Math.Clamp((positions[at].X - frame.X) / frame.SizeX, 0, 1) / 2;
                    // Half a texel inside its half, where no color of the
                    // other one is mixed in.
                    double u = side == 1 ? Math.Clamp(1 - across, 0.5 + inside, 1 - inside) : Math.Clamp(across, inside, 0.5 - inside);
                    layout.Add(new Point(u, Math.Clamp((frame.Z + frame.SizeZ - positions[at].Z) / frame.SizeZ, 0, 1)));
                }
                corners[i] = index;
            }
            var made = new MeshGeometry3D
            {
                Positions = new Point3DCollection(places),
                TextureCoordinates = new PointCollection(layout),
                TriangleIndices = new Int32Collection(corners),
            };
            if (normals != null) made.Normals = new Vector3DCollection(turned);
            made.Freeze();
            return made;

            static T[] ToArray<T>(ICollection<T> from)
            {
                var to = new T[from.Count];
                from.CopyTo(to, 0);
                return to;
            }
        }

        /// <summary>Whether each triangle belongs to the back half. The
        /// creases of a body cut it into panels, and a panel belongs to one
        /// half as a whole: the half it looks to, or, when it looks to
        /// neither or to both, the one of the panels it borders on the most.
        /// Such a panel is the wall of a screw's hole or of the seam, or a
        /// well for a trigger. So the border between the halves runs in the
        /// seam of the real controller, and no wall has streaks of the other
        /// half's color. A panel that looks both ways and is a large part of
        /// the body is one whose halves run into each other without a crease.
        /// There the border is the line in which the surface turns to the
        /// back (<see cref="TurnOf"/>), and a triangle that the line crosses
        /// is cut in it: the arrays then hold the pieces.</summary>
        internal static bool[] SidesOf(ref Point3D[] positions, ref Vector3D[] normals, ref int[] indices)
        {
            // The cosine of a crease's angle, 45 degrees. How much of its
            // direction a triangle has to look to the front or the back. How
            // many times one side of a panel must outweigh the other. The
            // share of the whole that is a large part. The share of the other
            // border from which on a pocket between the halves belongs to the
            // back: one sees it through a gap, in the shade. The share of the
            // whole from which on ground counts for the line between halves
            // that run into each other.
            const double crease = 0.7071, clear = 0.35, outweighs = 10, large = 0.1, even = 0.8, piece = 0.01;
            const byte none = 0, front = 1, rear = 2, both = 3;

            var back = new bool[indices.Length / 3];
            var looks = new Vector3D[back.Length];
            // Corners at one place are one.
            var places = new Dictionary<Point3D, int>(positions.Length);
            var corner = new int[positions.Length];
            for (int v = 0; v < corner.Length; v++)
                corner[v] = places.TryGetValue(positions[v], out int first) ? first : places[positions[v]] = v;

            // The panels: triangles that meet at an edge without a crease.
            var lead = new int[back.Length];
            for (int t = 0; t < lead.Length; t++) lead[t] = t;
            int Panel(int t)
            {
                while (lead[t] != t) t = lead[t] = lead[lead[t]];
                return t;
            }
            var open = new Dictionary<long, int>(indices.Length / 2);
            var smooth = new List<(int One, int Other)>();
            var creases = new List<(int One, int Other, double Length)>();
            var sizes = new double[back.Length];
            var area = new double[back.Length];
            var ahead = new double[back.Length];
            var behind = new double[back.Length];
            double whole = 0;
            for (int t = 0; t < back.Length; t++)
            {
                Point3D a = positions[indices[3 * t]], b = positions[indices[3 * t + 1]], c = positions[indices[3 * t + 2]];
                var look = Vector3D.CrossProduct(b - a, c - a);
                double size = look.Length;
                back[t] = look.Y > 0;
                whole += area[t] = sizes[t] = size;
                if (size > 0) looks[t] = look / size;
                if (looks[t].Y > clear) behind[t] = size;
                else if (looks[t].Y < -clear) ahead[t] = size;
                for (int k = 0; k < 3; k++)
                {
                    int from = corner[indices[3 * t + k]], to = corner[indices[3 * t + (k + 1) % 3]];
                    long edge = from < to ? (long)from << 32 | (uint)to : (long)to << 32 | (uint)from;
                    if (!open.Remove(edge, out int other)) open[edge] = t;
                    else if (Vector3D.DotProduct(looks[t], looks[other]) <= crease) creases.Add((t, other, (positions[from] - positions[to]).Length));
                    else
                    {
                        lead[Panel(t)] = Panel(other);
                        smooth.Add((t, other));
                    }
                }
            }

            for (int t = 0; t < back.Length; t++)
                if (Panel(t) is var panel && panel != t)
                {
                    area[panel] += area[t];
                    ahead[panel] += ahead[t];
                    behind[panel] += behind[t];
                }
            var side = new byte[back.Length];
            for (int t = 0; t < back.Length; t++)
                if (lead[t] == t)
                    side[t] = ahead[t] > outweighs * behind[t] ? front : behind[t] > outweighs * ahead[t] ? rear
                        : area[t] >= large * whole ? both : none;

            // Halves that run into each other.
            double[] turn = null;
            if (Array.IndexOf(side, both) >= 0)
            {
                for (int t = 0; t < back.Length; t++)
                    if (side[Panel(t)] != both) sizes[t] = 0;
                turn = TurnOf(positions, normals, indices, corner, looks, sizes, smooth, piece * whole);
                for (int t = 0; t < back.Length; t++)
                    if (side[Panel(t)] == both)
                        back[t] = turn[indices[3 * t]] + turn[indices[3 * t + 1]] + turn[indices[3 * t + 2]] > 0;
            }

            // The other panels, from the decided ones on.
            var lengths = new Dictionary<int, (double Front, double Rear)>();
            do
            {
                lengths.Clear();
                foreach (var (one, other, length) in creases)
                {
                    Border(one, other, length);
                    Border(other, one, length);
                }
                foreach (var (panel, (ofFront, ofRear)) in lengths) side[panel] = ofRear >= even * ofFront ? rear : front;
            }
            while (lengths.Count > 0);

            void Border(int wall, int beside, double length)
            {
                int panel = Panel(wall);
                byte known = side[Panel(beside)];
                if (side[panel] != none || known == none) return;
                lengths.TryGetValue(panel, out var sum);
                if (known == rear || known == both && back[beside]) sum.Rear += length;
                else sum.Front += length;
                lengths[panel] = sum;
            }

            for (int t = 0; t < back.Length; t++)
                if (side[Panel(t)] is front or rear) back[t] = side[Panel(t)] == rear;
            if (turn == null) return back;

            // The triangles that the line crosses, in three pieces.
            var points = new List<Point3D>(positions);
            var turned = normals == null ? null : new List<Vector3D>(normals);
            var corners = new List<int>(indices.Length);
            var sides = new List<bool>(back.Length);
            var cuts = new Dictionary<long, int>();
            for (int t = 0; t < back.Length; t++)
            {
                int i = indices[3 * t], j = indices[3 * t + 1], k = indices[3 * t + 2];
                bool first = InBack(i), second = InBack(j), third = InBack(k);
                if (side[Panel(t)] != both || first == second && second == third)
                {
                    Add(i, j, k, back[t]);
                    continue;
                }
                // The corner that is alone in its half comes first.
                if (first == third) (i, j, k) = (j, k, i);
                else if (first == second) (i, j, k) = (k, i, j);
                int one = Cut(i, j), other = Cut(i, k);
                Add(i, one, other, InBack(i));
                Add(one, j, k, !InBack(i));
                Add(one, k, other, !InBack(i));
            }
            positions = points.ToArray();
            normals = turned?.ToArray();
            indices = corners.ToArray();
            return sides.ToArray();

            bool InBack(int v) => turn[v] > 0;
            void Add(int i, int j, int k, bool ofBack)
            {
                corners.Add(i);
                corners.Add(j);
                corners.Add(k);
                sides.Add(ofBack);
            }
            int Cut(int from, int to)
            {
                // The same way around from both triangles, for the same place.
                if (corner[from] > corner[to]) (from, to) = (to, from);
                long edge = (long)from << 32 | (uint)to;
                if (cuts.TryGetValue(edge, out int made)) return made;
                double at = turn[from] / (turn[from] - turn[to]);
                points.Add(points[from] + at * (points[to] - points[from]));
                if (turned != null)
                {
                    var normal = turned[from] + at * (turned[to] - turned[from]);
                    if (normal.Length > 0) normal.Normalize();
                    turned.Add(normal);
                }
                return cuts[edge] = points.Count - 1;
            }
        }

        /// <summary>Where the halves of a body meet that run into each other:
        /// less than nothing at a corner of the front half, more at one of the
        /// back half, and nothing in the line between them. The ground falls
        /// into large pieces that look to one side, and small ground between
        /// them, which stands upright or is the wall of a slot or a screw's
        /// hole. A large piece is the front's when it looks to the front and
        /// lies in the front half of the depth. Every other one is the
        /// back's, the inner sides of both shells too: they are seen from
        /// behind alone, through the gaps around the battery's cover and the
        /// bumpers. Small ground is of the half that it touches. Where it
        /// touches both or none, its depth says it: the upright side of the
        /// Steam Deck with the vents is the front's. At the corners that
        /// both halves touch the normals of the mesh say how far the surface
        /// has turned, so the line is as smooth as the body.</summary>
        /// <param name="corner">The first corner at the place of each.</param>
        /// <param name="sizes">The size of each triangle of the body, and
        /// zero for a triangle that belongs to another panel.</param>
        /// <param name="smooth">The triangles that meet at an edge without a
        /// crease.</param>
        /// <param name="large">The size of a large piece.</param>
        private static double[] TurnOf(Point3D[] positions, Vector3D[] normals, int[] indices, int[] corner,
            Vector3D[] looks, double[] sizes, List<(int One, int Other)> smooth, double large)
        {
            // How much of its direction ground that is not upright looks to
            // one side, which is more than the ripples of these meshes have.
            // How far from the line a corner is that touches one half alone.
            const double upright = 0.06, least = 0.01;

            var ground = new int[sizes.Length];
            for (int t = 0; t < ground.Length; t++) ground[t] = t;
            int Ground(int t)
            {
                while (ground[t] != t) t = ground[t] = ground[ground[t]];
                return t;
            }
            int Way(int t) => looks[t].Y > upright ? 1 : looks[t].Y < -upright ? -1 : 0;
            foreach (var (one, other) in smooth)
                if (Way(one) == Way(other)) ground[Ground(one)] = Ground(other);
            var area = new double[sizes.Length];
            for (int t = 0; t < sizes.Length; t++) area[Ground(t)] += sizes[t];
            var isLarge = new bool[sizes.Length];
            for (int t = 0; t < sizes.Length; t++) isLarge[t] = Way(t) != 0 && area[Ground(t)] >= large;
            foreach (var (one, other) in smooth)
                if (!isLarge[one] && !isLarge[other]) ground[Ground(one)] = Ground(other);

            // The depth each ground lies in, as the sum over its corners.
            var depth = new double[sizes.Length];
            var weight = new double[sizes.Length];
            double ahead = double.MaxValue, behind = double.MinValue;
            for (int i = 0; i < indices.Length; i++)
            {
                if (sizes[i / 3] == 0) continue;
                double y = positions[indices[i]].Y;
                ahead = Math.Min(ahead, y);
                behind = Math.Max(behind, y);
                depth[Ground(i / 3)] += y * sizes[i / 3];
                weight[Ground(i / 3)] += sizes[i / 3];
            }
            bool LiesBehind(int one) => depth[one] / weight[one] > (ahead + behind) / 2;

            // What the small ground touches, at the places of its corners.
            var ofFront = new bool[positions.Length];
            var ofBack = new bool[positions.Length];
            for (int i = 0; i < indices.Length; i++)
            {
                if (sizes[i / 3] == 0 || !isLarge[i / 3]) continue;
                bool isBack = Way(i / 3) > 0 || LiesBehind(Ground(i / 3));
                (isBack ? ofBack : ofFront)[corner[indices[i]]] = true;
            }
            var byFront = new bool[sizes.Length];
            var byBack = new bool[sizes.Length];
            for (int i = 0; i < indices.Length; i++)
            {
                if (sizes[i / 3] == 0 || isLarge[i / 3]) continue;
                byFront[Ground(i / 3)] |= ofFront[corner[indices[i]]];
                byBack[Ground(i / 3)] |= ofBack[corner[indices[i]]];
            }
            for (int i = 0; i < indices.Length; i++)
            {
                if (sizes[i / 3] == 0 || isLarge[i / 3]) continue;
                int one = Ground(i / 3);
                bool isBack = byFront[one] == byBack[one] ? LiesBehind(one) : byBack[one];
                (isBack ? ofBack : ofFront)[corner[indices[i]]] = true;
            }

            var turn = new double[positions.Length];
            for (int v = 0; v < turn.Length; v++)
            {
                turn[v] = (normals == null ? 0 : normals[v].Y) - upright;
                if (!ofBack[corner[v]]) turn[v] = Math.Min(turn[v], -least);
                else if (!ofFront[corner[v]]) turn[v] = Math.Max(turn[v], least);
            }
            return turn;
        }

        /// <summary>Paint every part registered under a pad-setting name,
        /// so a control made of several meshes stays one color.</summary>
        protected void PaintTarget(string padSettingName, Material material)
        {
            if (!ButtonMap.TryGetValue(padSettingName, out var list)) return;
            foreach (var g in list)
                Paint(g, material);
        }

        /// <summary>Applies a material to every GeometryModel3D in the
        /// group (front and back faces).</summary>
        protected static void ApplyMaterial(Model3DGroup group, Material material)
        {
            foreach (var child in group.Children)
                if (child is GeometryModel3D geo)
                {
                    geo.Material = material;
                    geo.BackMaterial = material;
                }
        }

        /// <summary>Colorways whose meshes are a copy of another colorway's.
        ///
        /// <para>A colorway is paint. Most of them are the same molded shell
        /// as a sibling, and shipping each one its own copy of the same 32
        /// meshes cost 83.6 MB of byte-identical text. Each entry here names
        /// the colorway that keeps the meshes, and only meshes that were
        /// verified identical were dropped, so a colorway that really does
        /// differ still ships its own.</para>
        ///
        /// <para>The lookup tries the colorway's own folder first, so a
        /// colorway listed here that keeps some meshes of its own still uses
        /// them. That is how Porsche 75th and Pulse Red work: 24 of their 32
        /// are shared and the other 8 are theirs.</para>
        ///
        /// <para>Every target keeps its full mesh set, so a lookup falls back
        /// once and never chains.</para></summary>
        private static readonly Dictionary<string, string> SharedGeometry =
            new(StringComparer.OrdinalIgnoreCase)
            {
                ["DS4.MagmaRed"] = "DS4.JetBlack",
                ["DualSense.GrayCamo"] = "DualSense.CosmicRed",
                ["DualSense.NovaPink"] = "DualSense.CosmicRed",
                ["DualSense.DeepEarthSterling"] = "DualSense.DeepEarthCobalt",
                ["DualSense.DeepEarthVolcanic"] = "DualSense.DeepEarthCobalt",
                ["XboxSeries.Robot"] = "XboxSeries.Carbon",
                ["XboxSeries.PulseRed"] = "XboxSeries.Carbon",
                ["XboxSeries.DeepPink"] = "XboxSeries.ElectricVolt",
                ["XboxSeries.ShockBlue"] = "XboxSeries.ElectricVolt",
                ["XboxSeries.VelocityGreen"] = "XboxSeries.ElectricVolt",
                ["XboxSeries.Porsche75th"] = "XboxSeries.ElectricVolt",
                ["XboxSeries.DaystrikeCamo"] = "XboxSeries.ElectricVolt",
            };

        protected Model3DGroup TryLoadModel(string filename)
        {
            var model = TryLoadModelFrom(_resourceModelName, filename);
            if (model == null && SharedGeometry.TryGetValue(_resourceModelName, out var shared))
                model = TryLoadModelFrom(shared, filename);
            if (model != null && s_parsedBy.TryGetValue(model, out var file))
                _files.Add(file);
            return model;
        }

        /// <summary>The files this model was built from, held for as long as
        /// the model is. A group built from a file holds the file while the
        /// group lives (<see cref="s_parsedBy"/>), but a rider decal's group
        /// is emptied into its host and dropped
        /// (<see cref="AttachRiderDecal"/>). Its file then had nothing
        /// holding it: the next collection let it go while the model still
        /// drew its meshes, and the next model read the file again. A Home
        /// card's <see cref="LiveModel"/> draws the model's meshes after the
        /// model is let go, so it holds these files too (<see cref="Files"/>).</summary>
        private readonly List<Model3DGroup> _files = new();

        /// <summary>The files this model was built from, for a
        /// <see cref="LiveModel"/> that outlives it.</summary>
        internal IReadOnlyList<Model3DGroup> Files => _files;

        private static Model3DGroup TryLoadModelFrom(string modelName, string filename)
        {
            var assembly = Assembly.GetExecutingAssembly();
            // MSBuild prefixes folder names starting with a digit (e.g. "3DModels" → "_3DModels")
            // but keeps hyphens and other characters as-is in resource names.
            // Search by suffix to avoid needing the exact prefix.
            //
            // Meshes are embedded Brotli-compressed, under the same name with
            // an objbr extension. Wavefront text is 184.6 MB of ASCII across
            // the set, which the bundle's own deflate takes to 49.2 MB and
            // Brotli to 32.4 MB.
            string suffix = $".{modelName}.{Path.GetFileNameWithoutExtension(filename)}.objbr";
            string resourceName = FindResource(new[] { suffix });
            if (resourceName == null)
                return null;

            lock (s_parsedGate)
            {
                if (s_parsed.TryGetValue(resourceName, out var held) && held.TryGetTarget(out var cached))
                    return Instance(cached);
            }

            using var stream = assembly.GetManifestResourceStream(resourceName);
            if (stream == null)
                return null;

            // ObjReader seeks, and a decompressing stream cannot, so the mesh
            // is expanded up front the way the texture loader expands an image.
            using var text = new MemoryStream();
            using (var brotli = new System.IO.Compression.BrotliStream(
                       stream, System.IO.Compression.CompressionMode.Decompress))
                brotli.CopyTo(text);
            text.Position = 0;

            var reader = new ObjReader();
            var model = reader.Read(text);
            if (model == null || !model.CanFreeze)
                return model;
            model.Freeze();
            return Instance(KeepFirst(s_parsed, s_parsedGate, resourceName, model));
        }

        /// <summary>Keeps what a caller has just read under its key, unless
        /// another caller kept its own copy while this one was reading.
        /// Returns the kept one either way. Two models built at the same
        /// moment both find nothing kept and both read the file, outside
        /// the gate. Each used to keep its own copy, the later over the
        /// earlier, so the model that read first held meshes no later model
        /// got, and what was meant to be read once was held twice. The
        /// first copy kept is now the one every model shares.</summary>
        internal static T KeepFirst<TKey, T>(Dictionary<TKey, WeakReference<T>> kept, object gate, TKey key, T read)
            where T : class
        {
            lock (gate)
            {
                if (kept.TryGetValue(key, out var held) && held.TryGetTarget(out var first))
                    return first;
                kept[key] = new WeakReference<T>(read);
                return read;
            }
        }

        /// <summary>Each mesh file as ObjReader reads it, frozen, kept while
        /// any model built from it lives (<see cref="s_parsedBy"/>). A file
        /// is read once for all of them: the controller's page and a Home
        /// card's still each built the same model at launch and each read
        /// every one of its files, some 250 MB of garbage a model, and the
        /// collections that followed held the poll loop up to 40 ms at a
        /// time in its first half minute (measured 2026-11-16).</summary>
        private static readonly Dictionary<string, WeakReference<Model3DGroup>> s_parsed = new();
        private static readonly object s_parsedGate = new();

        /// <summary>The file a model's group was built from, held for as
        /// long as the group is.</summary>
        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Model3DGroup, Model3DGroup> s_parsedBy = new();

        /// <summary>A model's own groups and parts around a file's frozen
        /// meshes and materials: the model paints its parts and moves its
        /// groups, and never changes a mesh, so the meshes are shared.</summary>
        private static Model3DGroup Instance(Model3DGroup parsed)
        {
            var copy = Copy(parsed);
            s_parsedBy.AddOrUpdate(copy, parsed);
            return copy;

            static Model3DGroup Copy(Model3DGroup source)
            {
                var group = new Model3DGroup { Transform = source.Transform };
                foreach (var child in source.Children)
                    group.Children.Add(child switch
                    {
                        Model3DGroup inner => Copy(inner),
                        GeometryModel3D part => new GeometryModel3D(part.Geometry, part.Material)
                        {
                            BackMaterial = part.BackMaterial,
                            Transform = part.Transform,
                        },
                        _ => child,
                    });
                return group;
            }
        }

        // ─────────────────────────────────────────────
        //  Dispose
        // ─────────────────────────────────────────────

        private bool _disposed;

        protected virtual void Dispose(bool disposing)
        {
            if (_disposed) return;
            if (disposing)
            {
                ButtonMap?.Clear();
                QuadrantMap?.Clear();
                ClickMap?.Clear();
                DefaultMaterials?.Clear();
                HighlightMaterials?.Clear();
                model3DGroup?.Children.Clear();
                _files.Clear();
            }
            _disposed = true;
        }

        public void Dispose()
        {
            Dispose(true);
            GC.SuppressFinalize(this);
        }
    }
}
