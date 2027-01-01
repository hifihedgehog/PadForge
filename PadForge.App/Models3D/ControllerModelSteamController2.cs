// 3D controller model system adapted from Handheld Companion
// https://github.com/Valkirie/HandheldCompanion
// Copyright (c) CasperH2O, Lesueur Benjamin, trippyone
// Licensed under CC BY-NC-SA 4.0
//
// Steam Controller (2026) mesh: Valve's own CAD, published with the
// hardware, CC BY-NC-SA 4.0. Valve released it as ONE merged solid with
// no part names, so unlike the 2015 pad there is nothing to read the
// mapping off. tools/steam_controller_2026_mesh.py recovers the parts:
// it splits the solid along its sharp edges, then names each piece by
// projecting it onto the front elevation from Valve's reference drawing.
// The bumpers, the triggers and the four rear buttons have no silhouette
// in a front view and are named by their position instead. The 2D art is
// drawn from these same parts, by tools/steam_controller_2026_art.py.
//
// The CAD is the bare plastic. The printed signs and the letters engraved
// in the bumpers and the triggers come from that drawing as well, through
// tools/steam_controller_2026_signs.py. The solid closes the wells the
// sticks stand in and the gaps around the trackpads and the dull buttons,
// and the rubber on its sticks is smooth.
// tools/steam_controller_2026_surfaces.py opens the wells and the gaps and
// knurls the rubber.

using System.Windows.Media;
using System.Windows.Media.Media3D;
using PadForge.Common.Shells;

namespace PadForge.Models3D
{
    /// <summary>
    /// Steam Controller (2026) model, serving the steam-controller-2
    /// profile.
    ///
    /// <para>Where the 2015 pad had one stick, two trackpads and no
    /// D-pad, this one carries two sticks, two square trackpads, a real
    /// D-pad and four rear buttons, so the two generations get separate
    /// meshes rather than sharing one.</para>
    ///
    /// <para>Rear-button handedness follows the translator, the same
    /// arrangement the Steam Deck model uses: R4 is Paddle1, L4 is
    /// Paddle2, R5 is Paddle3 and L5 is Paddle4.</para>
    /// </summary>
    public class ControllerModelSteamController2 : ControllerModelBase
    {
        private readonly Model3DGroup LeftPad, RightPad;
        private readonly Model3DGroup LeftPadFace, RightPadFace;
        private readonly Model3DGroup QuickAccess;
        private readonly Model3DGroup L4, L5, R4, R5;

        public ControllerModelSteamController2(ShellLook shell = null) : base("SteamController2", null, shell)
        {
            // ── Rotation points ─────────────────────────
            // Each is the mesh's own center in X and Z with its rear edge
            // in Y, the construction the Xbox 360 model uses, read off
            // the converted meshes rather than eyeballed.
            JoystickRotationPointCenterLeftMillimeter = new Vector3D(-23.13f, -28.26f, -31.35f);
            JoystickRotationPointCenterRightMillimeter = new Vector3D(23.08f, -28.26f, -31.34f);
            JoystickMaxAngleDeg = 18.0f;

            ShoulderTriggerRotationPointCenterLeftMillimeter = new Vector3D(-47.73f, 15.11f, -6.25f);
            ShoulderTriggerRotationPointCenterRightMillimeter = new Vector3D(47.73f, 15.11f, -6.24f);
            TriggerMaxAngleDeg = 14.0f;

            UpwardVisibilityRotationAxisLeft = new Vector3D(1, 0, 0);
            UpwardVisibilityRotationAxisRight = new Vector3D(1, 0, 0);
            UpwardVisibilityRotationPointLeft = new Vector3D(-47.7f, -14.1f, -1.1f);
            UpwardVisibilityRotationPointRight = new Vector3D(47.7f, -14.1f, -1.1f);

            // ── Mappable controls the standard table does not cover ──
            LeftPad = LoadModel("LeftPadTouch.obj");
            RegisterButton("LeftTouchpadClick", LeftPad);
            model3DGroup.Children.Add(LeftPad);

            RightPad = LoadModel("RightPadTouch.obj");
            RegisterButton("RightTouchpadClick", RightPad);
            model3DGroup.Children.Add(RightPad);

            // The pad's touch FACE, cut out of the assembly by
            // tools/steam_controller_2026_pads.py. It registers to the same
            // click, so it lights with the pad, and the finger dot rides it
            // rather than the assembly: the surround's corner blocks and rim
            // put the assembly's plane 2 mm past the pad's edge on every
            // side, which is what pushed the dot off the pad.
            LeftPadFace = LoadModel("LeftPadFace.obj");
            RegisterButton("LeftTouchpadClick", LeftPadFace);
            model3DGroup.Children.Add(LeftPadFace);

            RightPadFace = LoadModel("RightPadFace.obj");
            RegisterButton("RightTouchpadClick", RightPadFace);
            model3DGroup.Children.Add(RightPadFace);

            // Both trackpads carry a touch preview. Finger 0 rides the left
            // pad and finger 1 the right, the split the frame packers use.
            Touchpad = LeftPad;
            TouchpadRight = RightPad;


            QuickAccess = LoadModel("ThreeDots.obj");
            RegisterButton("ButtonQuickAccess", QuickAccess);
            model3DGroup.Children.Add(QuickAccess);

            R4 = LoadModel("R4.obj");
            RegisterButton("Paddle1", R4);
            model3DGroup.Children.Add(R4);

            L4 = LoadModel("L4.obj");
            RegisterButton("Paddle2", L4);
            model3DGroup.Children.Add(L4);

            R5 = LoadModel("R5.obj");
            RegisterButton("Paddle3", R5);
            model3DGroup.Children.Add(R5);

            L5 = LoadModel("L5.obj");
            RegisterButton("Paddle4", L5);
            model3DGroup.Children.Add(L5);

            PaintEverything();

            // The printed signs: the letters, the Steam logo, View, Menu and
            // the three dots. Each rides its button and shares its
            // highlight, the arrangement the Steam Deck model uses, and
            // comes after the paint pass, which would repaint it in the
            // cap's color. The real pad prints all of them in one light
            // gray, the letters included.
            var sign = Mat("#D4D4D4");
            AddRiderTo("ButtonA", "B1-Symbol.obj", sign);
            AddRiderTo("ButtonB", "B2-Symbol.obj", sign);
            AddRiderTo("ButtonX", "B3-Symbol.obj", sign);
            AddRiderTo("ButtonY", "B4-Symbol.obj", sign);
            AddRiderTo("ButtonGuide", "SpecialIcon.obj", sign);
            AddRiderTo("ButtonBack", "BackIcon.obj", sign);
            AddRiderTo("ButtonStart", "StartIcon.obj", sign);
            AddRiderTo("ButtonQuickAccess", "ThreeDotsIcon.obj", sign);

            // The letters engraved in the bumpers, the triggers and the rear
            // buttons. This view casts no shadows, so a groove in its
            // button's own color hardly shows. The inside of each groove is
            // a part of its own, painted dark, the way the letters look on
            // the real pad. It goes inside its button's group: L2 and R2
            // turn with the trigger, and every one lights with its button.
            var dark = Mat("#0A0A0B");
            AttachRiderDecal(ButtonMap["LeftShoulder"][0], "L1-Symbol.obj", dark);
            AttachRiderDecal(ButtonMap["RightShoulder"][0], "R1-Symbol.obj", dark);
            AttachRiderDecal(LeftShoulderTrigger, "Shoulder-Left-Trigger-Symbol.obj", dark);
            AttachRiderDecal(RightShoulderTrigger, "Shoulder-Right-Trigger-Symbol.obj", dark);
            AttachRiderDecal(R4, "R4-Symbol.obj", dark);
            AttachRiderDecal(L4, "L4-Symbol.obj", dark);
            AttachRiderDecal(R5, "R5-Symbol.obj", dark);
            AttachRiderDecal(L5, "L5-Symbol.obj", dark);

            // The black plate on the back that leaves VALVE open. It is
            // part of the shell and belongs to no button.
            AddCosmetic("ValvePlate.obj", dark);

            // The open wells the sticks stand in, the gaps around the
            // trackpads and the dull buttons, and the small light between
            // View and Menu, which is dark. They belong to the shell.
            AddCosmetic("Gaps.obj", Mat("#050506"));
        }

        private void AddRiderTo(string padSettingName, string filename, Material material)
        {
            var rider = TryLoadModel(filename);
            if (rider == null) return;
            Paint(rider, material);
            model3DGroup.Children.Add(rider);
            if (ButtonMap.TryGetValue(padSettingName, out var list))
                list.Add(rider);
        }

        private void AddCosmetic(string filename, Material material)
        {
            var group = TryLoadModel(filename);
            if (group == null) return;
            Paint(group, material);
            model3DGroup.Children.Add(group);
        }

        /// <summary>Resting colors, calibrated against the black controllers
        /// this tree already ships. The viewport's rig is a #999999 sun, a
        /// #666666 ambient, a #595959 headlight and the ember rim, so a
        /// front-facing surface shows at about 1.3 times its hex. The three
        /// approved dark textures (DS4 Jet Black, Switch 2 Pro, DualSense
        /// Midnight) all have a body median near #202224, and the Switch 2
        /// Pro class's accent constants give the scale above it. Two earlier
        /// palettes were wrong for the same reason: one sampled 2D art, one
        /// assumed the rig was a third as bright as it is.
        ///
        /// <para>Face buttons stay dark for the same reason as the 2015
        /// pad. Valve prints the glyph on a black cap, and the glyphs are
        /// parts of their own, painted in the constructor.</para></summary>
        private void PaintEverything()
        {
            var body    = Mat("#202224");
            var shell   = Mat("#26272A");
            var black   = Mat("#0E0F10");
            // The knurled rubber of the sticks, a picture of the ring laid
            // flat.
            var knurl   = LoadTexturedMaterial("Knurl.png");

            Paint(MainBody, body);
            Paint(LeftThumbRing, knurl);
            Paint(RightThumbRing, knurl);
            Paint(LeftShoulderTrigger, shell);
            Paint(RightShoulderTrigger, shell);
            PaintTarget("LeftShoulder", shell);
            PaintTarget("RightShoulder", shell);
            // The trackpads, View, Menu, the Steam button and the three dots
            // are as dull and as dark as the shell.
            foreach (var t in new[] { "LeftTouchpadClick", "RightTouchpadClick",
                                      "ButtonBack", "ButtonStart", "ButtonGuide", "ButtonQuickAccess" })
                PaintTarget(t, body);
            // The D-pad and the sticks, but for their rubber rings, are the
            // same glossy black as the letter buttons.
            foreach (var t in new[] { "ButtonA", "ButtonB", "ButtonX", "ButtonY",
                                      "DPadUp", "DPadDown", "DPadLeft", "DPadRight",
                                      "LeftThumbButton", "RightThumbButton" })
                PaintTarget(t, black);
            foreach (var t in new[] { "Paddle1", "Paddle2", "Paddle3", "Paddle4" })
                PaintTarget(t, shell);
        }

        /// <summary>LeftPadFace.obj IS the touch face, so there is no bezel
        /// left to crop. The 1.2 percent this used to carry was measured off
        /// the whole pad assembly, before the face was cut out of it.</summary>
        public override double TouchpadXInsetFrac => 0.0;
        public override double TouchpadZTopInsetFrac => 0.0;
        public override double TouchpadZBottomInsetFrac => 0.0;

        /// <summary>The finger dot rides the pad's FACE, not the whole pad
        /// assembly. The assembly carries four corner blocks and a rim that
        /// stand outside the touch area, and fitting a plane across them put
        /// the dot's travel about 2 mm past the pad's edge on every
        /// side.</summary>
        public override Model3DGroup[] TouchParts0 => new[] { LeftPadFace };
        public override Model3DGroup[] TouchParts1 => new[] { RightPadFace };

        private static Material Mat(string hex) =>
            new DiffuseMaterial(new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex)));

        /// <summary>The preview camera is fixed, so every model carries a
        /// constant scale that brings its authoring size to the framing the
        /// camera expects. The Xbox 360 mesh is the reference at 151.45 mm
        /// across, and Valve's CAD puts this pad at 158.70 mm.</summary>
        public override double ModelScale => 151.45 / 158.70;

    }
}
