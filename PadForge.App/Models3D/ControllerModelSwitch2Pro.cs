// 3D controller model system adapted from Handheld Companion
// https://github.com/Valkirie/HandheldCompanion
// Copyright (c) CasperH2O, Lesueur Benjamin, trippyone
// Licensed under CC BY-NC-SA 4.0
//
// Switch 2 Pro Controller mesh: purchased hado CGTrader model
// (https://www.cgtrader.com/3d-models/electronics/computer/pro-controller-2),
// split into per-part OBJs from the single welded 53k-poly source via
// loose-part separation. Part positions verified against the physical
// Switch 2 Pro layout; palette sampled from the model's base-color texture.

using System;
using System.Reflection;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
using PadForge.Common.Shells;

namespace PadForge.Models3D
{
    /// <summary>
    /// Nintendo Switch 2 Pro Controller model. Serves every Nintendo slot
    /// (both the switch-pro and switch2-pro profile families, the same
    /// arrangement as Xbox One, Elite and Adaptive profiles riding the
    /// Xbox Series mesh).
    /// B1–B4 mesh files are assigned by NINTENDO LABEL, not position:
    /// the raw→preview bridge maps wire button 1 (physical A, right
    /// position) to "ButtonA", so B1.obj IS the right-position button.
    /// </summary>
    public class ControllerModelSwitch2Pro : ControllerModelBase
    {
        // Switch-2-specific mesh groups
        private readonly Model3DGroup Capture;
        private readonly Model3DGroup CButton;
        private readonly Model3DGroup GL, GR;
        private readonly Model3DGroup LED1, LED2, LED3, LED4;
        private readonly Model3DGroup WellFill;
        private readonly Model3DGroup InnerLiner;

        /// <param name="enableSwitch2Controls">Wire the C / GL / GR meshes
        /// into the click-to-record + highlight maps. False on an original
        /// Switch Pro profile, which renders this mesh but has no wire for
        /// those three, so they draw and never respond. Same arrangement as
        /// Xbox One / Elite / Adaptive borrowing the Series mesh and getting
        /// an inert Share button.</param>
        public ControllerModelSwitch2Pro(bool enableSwitch2Controls = true, ShellLook shell = null) : base("Switch2Pro", null, shell)
        {
            // ── Textured material ───────────────────────
            // The split parts keep their UVs into the model's single
            // texture atlas, so one baked diffuse (base color × ambient
            // occlusion, since WPF 3D has no PBR) serves every source
            // part: glyphs, d-pad arrows, and panel lines all come from
            // the texture. Generated parts (stick rings, motors) and the
            // LEDs have synthetic UVs and keep flat materials.
            var MaterialTextured = LoadTexturedMaterial("Switch2Pro_Diffuse.png");

            var ColorStick  = (Color)ColorConverter.ConvertFromString("#3A3B3D");
            var ColorLEDOff = (Color)ColorConverter.ConvertFromString("#5D6266");
            var ColorSeam   = (Color)ColorConverter.ConvertFromString("#26272A");
            var MaterialStick  = new DiffuseMaterial(new SolidColorBrush(ColorStick));
            var MaterialLEDOff = new DiffuseMaterial(new SolidColorBrush(ColorLEDOff));
            // Near-black for the seam plugs: whatever shows through a slit
            // gap should read as seam shadow, not as a lit surface.
            var MaterialSeam = new DiffuseMaterial(new SolidColorBrush(ColorSeam));

            // Player-1 LED uses the app accent brush, like DualSense.
            Brush accentBrush;
            try { accentBrush = (Brush)System.Windows.Application.Current.Resources["AccentButtonBackground"]; }
            catch { accentBrush = new SolidColorBrush(Color.FromRgb(0x21, 0x96, 0xF3)); }
            var MaterialLEDOn = new DiffuseMaterial(accentBrush);

            // ── Rotation points (derived from the exported part bounds:
            //    stick caps center (−39.6, −21.2, 19.7) / (17.7, −19.7,
            //    −1.2), pivot set at the cap base plane inside the well;
            //    triggers c=(±42.8, 7.1, 44.4), hinge a third up them) ──
            JoystickRotationPointCenterLeftMillimeter  = new Vector3D(-39.6f, -10.0f, 19.7f);
            JoystickRotationPointCenterRightMillimeter = new Vector3D( 17.7f, -10.0f, -1.2f);
            JoystickMaxAngleDeg = 14.0f;

            // ZL/ZR never actually reached the bumper at 8 deg, so this
            // was not a collision here -- but the hinge sat at 0.88 of
            // the trigger's height like the rest of the fleet, and the
            // paddle pivoted from its top edge rather than swinging.
            // Same rule, its own bounds; clearance goes 2.48 -> 3.56 mm.
            ShoulderTriggerRotationPointCenterLeftMillimeter  = new Vector3D(-42.8f, 3.91f, 42.45f);
            ShoulderTriggerRotationPointCenterRightMillimeter = new Vector3D( 42.8f, 3.91f, 42.45f);
            // ZL/ZR are short-travel digital paddles that snap to full
            // pull; the DualSense's 16 deg drove them through the rail.
            TriggerMaxAngleDeg = 8.0f;

            UpwardVisibilityRotationAxisLeft  = new Vector3D(1, 0, 0);
            UpwardVisibilityRotationAxisRight = new Vector3D(1, 0, 0);
            UpwardVisibilityRotationPointLeft  = new Vector3D(-45.0f, -15.0f, 48.0f);
            UpwardVisibilityRotationPointRight = new Vector3D( 45.0f, -15.0f, 48.0f);

            // ── Load Switch-2-specific meshes ───────────
            // Capture is a real input on the raw surface (wire button 13,
            // preview name "ButtonShare", the same grammar slot Xbox
            // Series Share rides), so it registers as a button.
            Capture = LoadModel("Capture.obj");
            RegisterButton("ButtonShare", Capture);
            model3DGroup.Children.Add(Capture);

            // C, GL and GR are real inputs on the switch2-pro wire (buttons
            // 20, 19 and 18 of its report 0x09 masks). On an ORIGINAL switch
            // -pro profile the wire has no entry for them, so registering
            // them there would make three dead meshes hoverable and
            // clickable: a click-to-record target that can never record.
            // The mesh still draws either way.
            CButton = LoadModel("CButton.obj");
            GL      = LoadModel("GL.obj");
            GR      = LoadModel("GR.obj");
            RegisterExtraButton("ButtonC", CButton, enableSwitch2Controls);
            RegisterExtraButton("LeftPaddle", GL, enableSwitch2Controls);
            RegisterExtraButton("RightPaddle", GR, enableSwitch2Controls);
            model3DGroup.Children.Add(CButton);
            model3DGroup.Children.Add(GL);
            model3DGroup.Children.Add(GR);

            // Hidden dark strip inside the top rail: the single-skin source
            // mesh has no interior, so elevated rear angles otherwise see
            // straight through the bumper/trigger seams to the background.
            WellFill = LoadModel("WellFill.obj");
            model3DGroup.Children.Add(WellFill);

            // MainBody displaced 1.2 mm inward along vertex normals. The
            // source parts meet with genuine slit gaps (faceplate-to-shell
            // seams, the paddle cutouts) that expose the dark interior as
            // spurious-looking triangles. The liner sits behind every seam
            // and, since WPF lights ignore occlusion, renders at surface
            // brightness, so slits read as seams instead of holes.
            InnerLiner = LoadModel("InnerLiner.obj");
            model3DGroup.Children.Add(InnerLiner);

            LED1 = LoadModel("LED1.obj");
            LED2 = LoadModel("LED2.obj");
            LED3 = LoadModel("LED3.obj");
            LED4 = LoadModel("LED4.obj");
            model3DGroup.Children.Add(LED1);
            model3DGroup.Children.Add(LED2);
            model3DGroup.Children.Add(LED3);
            model3DGroup.Children.Add(LED4);

            // ── Per-button materials ────────────────────
            // Every source part is textured, including the stick caps
            // (their rubber ring detail lives in the atlas).
            foreach (var (target, _) in ButtonMap)
            {
                if (ButtonMap.TryGetValue(target, out var list))
                    foreach (var grp in list)
                    {
                        SetMaterial(grp, MaterialTextured);
                        DefaultMaterials[grp] = MaterialTextured;
                    }
            }

            // ── Generic / specific materials ────────────
            foreach (Model3DGroup child in model3DGroup.Children)
            {
                if (DefaultMaterials.ContainsKey(child)) continue;

                if (child == LED1)
                {
                    SetMaterial(child, MaterialLEDOn);
                    DefaultMaterials[child] = MaterialLEDOn;
                    continue;
                }

                if (child == LED2 || child == LED3 || child == LED4)
                {
                    SetMaterial(child, MaterialLEDOff);
                    DefaultMaterials[child] = MaterialLEDOff;
                    continue;
                }

                // Generated meshes with synthetic UVs stay flat.
                if (child == WellFill || child == InnerLiner)
                {
                    SetMaterial(child, MaterialSeam);
                    DefaultMaterials[child] = MaterialSeam;
                    continue;
                }
                // Motors stay flat. The stick rings are the textured cap
                // heads (XBOXONE reference: ring = whole cap, stick =
                // stem+base) and fall through to the atlas material.
                if (child == LeftMotor || child == RightMotor)
                {
                    SetMaterial(child, MaterialStick);
                    DefaultMaterials[child] = MaterialStick;
                    continue;
                }

                // Everything else split from the source mesh (body shell,
                // triggers, C button, GL/GR) reads from the atlas.
                SetMaterial(child, MaterialTextured);
                DefaultMaterials[child] = MaterialTextured;
            }

            DrawAccentHighlights();

            // ── Printed signs ───────────────────────────
            // The black print on the shell (the logo between minus and
            // plus, the Nintendo sign and the type line on the back), the
            // letters on A, B, X and Y and the arrows of the directional
            // pad are meshes of their own, because the atlas has only a few
            // texels for a letter's stroke.
            // tools/switch2_pro_signs.py cuts them out of the parts they are
            // printed on. Each goes inside its part's group after the
            // material pass: a letter takes its button's clicks and leaves
            // with its color while the button is lit, and the black print
            // belongs to the shell, which takes no click. An original Switch
            // Pro profile has that controller's print: the logo without the
            // 2, and its own type number.
            AttachRiderDecal(MainBody, enableSwitch2Controls ? "Logo.obj" : "Logo-First.obj", Print("#070708"));
            var letter = Print("#C6C8C9");
            AttachRiderDecal(ButtonMap["ButtonA"][0], "B1-Symbol.obj", letter);
            AttachRiderDecal(ButtonMap["ButtonB"][0], "B2-Symbol.obj", letter);
            AttachRiderDecal(ButtonMap["ButtonX"][0], "B3-Symbol.obj", letter);
            AttachRiderDecal(ButtonMap["ButtonY"][0], "B4-Symbol.obj", letter);
            var arrow = Print("#B4B7B9");
            foreach (string direction in new[] { "DPadUp", "DPadDown", "DPadLeft", "DPadRight" })
                AttachRiderDecal(ButtonMap[direction][0], direction + "-Symbol.obj", arrow);
        }

        private static Material Print(string hex) =>
            new DiffuseMaterial(new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex)));

        /// <summary>The split mesh is real-world scale (MainBody width
        /// 148.0 mm). The shared viewport camera is sized for DS4-class
        /// meshes (165.7 mm), so scale up to match the framing.</summary>
        public override double ModelScale => 1.02;

        private static void SetMaterial(Model3DGroup group, Material material)
        {
            if (group.Children.Count > 0 && group.Children[0] is GeometryModel3D geo)
            {
                geo.Material = material;
                geo.BackMaterial = material;
            }
        }
    }
}
