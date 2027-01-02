// 3D controller model system adapted from Handheld Companion
// https://github.com/Valkirie/HandheldCompanion
// Copyright (c) CasperH2O, Lesueur Benjamin, trippyone
// Licensed under CC BY-NC-SA 4.0
//
// Xbox Series X|S controller mesh: purchased hado CGTrader model,
// split per-part (33 shells classified, hybrid d-pad disc bisected
// into four wedges, sticks neck-split into cap-head ring groups and
// stem/base click groups). Colorway atlas sets: Carbon Black and
// Robot White, with more variants sharing this mesh.

using System.Linq;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using PadForge.Common.Shells;

namespace PadForge.Models3D
{
    /// <summary>
    /// Xbox Series controller model. Replaces the Xbox One stand-in for
    /// Series profiles and carries a real Share button (RegisterButton
    /// "ButtonShare"). Decal overlay draws after the opaque parts and
    /// the transparent trim last, per the layering contract.
    /// </summary>
    public class ControllerModelXboxSeries : ControllerModelBase
    {
        public static readonly string[] AppearanceIds =
        {
            "Carbon", "Robot", "ElectricVolt", "DaystrikeCamo", "HaloInfinite",
            "Starfield", "StellarShift", "DeepPink", "Porsche75th",
            "VelocityGreen", "PulseRed", "ShockBlue", "Remix",
            "Sonic",
            "Razer", "CaptainAmerica", "BobaFett", "Mandalorian",
            "Stormtrooper", "DarthVader", "Squadrons",
        };
        public static readonly string[] AppearanceNames =
        {
            "Carbon Black", "Robot White", "Electric Volt", "Daystrike Camo", "Halo Infinite",
            "Starfield", "Stellar Shift", "Deep Pink", "Porsche 75th Anniversary",
            "Velocity Green", "Pulse Red", "Shock Blue", "Remix",
            "Sonic the Hedgehog",
            "Razer", "Captain America", "Star Wars: Boba Fett", "Star Wars: The Mandalorian",
            "Star Wars: Stormtrooper", "Star Wars: Darth Vader", "Star Wars: Squadrons",
        };

        private readonly Model3DGroup ShareButton;
        private readonly Model3DGroup DecalOverlay;
        private readonly Model3DGroup TransparentTrim;

        private static string Validate(string appearance)
            => System.Array.IndexOf(AppearanceIds, appearance) >= 0 ? appearance : AppearanceIds[0];

        private static bool HasCustomShell(string appearance)
            => appearance is "Sonic" or "Razer" or "CaptainAmerica" or "BobaFett"
                or "Mandalorian" or "Stormtrooper" or "DarthVader" or "Squadrons";

        /// <param name="enableShare">Wire the Share mesh into the click
        /// and highlight maps. Only Series profiles have that button;
        /// Xbox One, Elite and Adaptive profiles render this same mesh,
        /// so for them Share stays present but inert.</param>
        /// <param name="look">The look of a shell over Carbon's meshes, or
        /// null.</param>
        public ControllerModelXboxSeries(string appearance = "Carbon", bool enableShare = true, ShellLook look = null)
            : base($"XboxSeries.{Validate(appearance)}", HasCustomShell(appearance) ? "XboxSeries.Carbon" : null, look)
        {
            var MaterialBody = LoadTexturedMaterial("Body.png");
            // The clear ABXY shells and the Starfield trigger covers are
            // the same molded plastic. Flat diffuse alone left them
            // barely there; the highlight is what reads as a shell over
            // the lettering rather than lettering printed on the button.
            var MaterialTransparent = AddGloss(
                TryLoadTexturedMaterial("Transparent.png")
                    ?? LoadTexturedMaterial("Body.png", 0.30), 0.60, 40.0);
            var MaterialDecal = LoadTexturedMaterial("Decal.png");

            // ── Rotation points (from part bounds: stick caps
            //    c=(−39.6/−30.3/21.4) and (20.0/−30.3/−3.0); triggers
            //    c=(±43.9, 1.1, 42.6), hinge at their top edge) ──
            JoystickRotationPointCenterLeftMillimeter  = new Vector3D(-39.6f, -18.0f, 21.4f);
            JoystickRotationPointCenterRightMillimeter = new Vector3D( 20.0f, -18.0f, -3.0f);
            JoystickMaxAngleDeg = 14.0f;

            // Hinge sits a third of the way up the trigger, not at its
            // top edge. Pinned at the top the paddle swept backwards and
            // drove 140 of 400 sampled vertices 1.85 mm inside the
            // bumper at full pull; here it clears by 0.19 mm. The
            // fraction (0.33 of the y span, 0.37 of the z span, measured
            // in the trigger's own bounds) is the Xbox One model's,
            // which has always deflected correctly.
            ShoulderTriggerRotationPointCenterLeftMillimeter  = new Vector3D(-43.9f, -3.29f, 40.15f);
            ShoulderTriggerRotationPointCenterRightMillimeter = new Vector3D( 43.9f, -3.29f, 40.15f);
            // Analog triggers with real travel; fitted so the tip stays
            // clear of the shell at full pull.
            TriggerMaxAngleDeg = 12.0f;

            // ── Series-specific meshes ──────────────────
            ShareButton = LoadModel("Share.obj");
            RegisterExtraButton("ButtonShare", ShareButton, enableShare);
            model3DGroup.Children.Add(ShareButton);

            // ── Materials ───────────────────────────────
            foreach (var (target, _) in ButtonMap)
            {
                if (ButtonMap.TryGetValue(target, out var list))
                    foreach (var grp in list)
                    {
                        ApplyMaterial(grp, MaterialBody);
                        DefaultMaterials[grp] = MaterialBody;
                    }
            }

            foreach (Model3DGroup child in model3DGroup.Children)
            {
                if (DefaultMaterials.ContainsKey(child)) continue;
                ApplyMaterial(child, MaterialBody);
                DefaultMaterials[child] = MaterialBody;
            }

            if (look != null) LeaveLettersOut(look.Shell);

            if (HasCustomShell(appearance))
            {
                // Custom shell art uses the Carbon mesh's UV layout.
                // Controls and their moving decals keep the original atlases.
                var shell = LoadTexturedMaterial("Shell.png", resourceModelName: ModelName);
                ApplyMaterial(MainBody, shell);
                DefaultMaterials[MainBody] = shell;
            }

            // The rear shell is a single skin, as the DualShock 3's is. Its
            // inside shows through the gaps around the caps and the D-pad,
            // and a light back stood there as bright slivers beside dark
            // caps. Nothing restores the body's materials, since it is never
            // a hover, press or flash target.
            var interior = new DiffuseMaterial(
                new SolidColorBrush(Color.FromRgb(0x10, 0x11, 0x12)));
            interior.Freeze();
            foreach (var child in MainBody.Children)
                if (child is GeometryModel3D geo)
                    geo.BackMaterial = interior;

            DrawAccentHighlights();

            // Rider decals move with their hosts: the stick caps' knurl
            // rings ride the cap-head ring groups, the dotted grip panels
            // ride the triggers and bumpers they are printed on.
            AttachRiderDecal(LeftThumbRing, "Decal-Joystick-Left-Ring.obj", MaterialDecal);
            AttachRiderDecal(RightThumbRing, "Decal-Joystick-Right-Ring.obj", MaterialDecal);
            AttachRiderDecal(LeftShoulderTrigger, "Decal-Shoulder-Left-Trigger.obj", MaterialDecal);
            AttachRiderDecal(RightShoulderTrigger, "Decal-Shoulder-Right-Trigger.obj", MaterialDecal);
            // Starfield's triggers carry CLEAR shells: they must rotate
            // with the trigger, so they ride the trigger groups instead of
            // sitting in the static Transparent trim (missing on every
            // other colorway, which makes these calls no-ops there).
            AttachRiderDecal(LeftShoulderTrigger, "Transparent-Shoulder-Left-Trigger.obj", MaterialTransparent);
            AttachRiderDecal(RightShoulderTrigger, "Transparent-Shoulder-Right-Trigger.obj", MaterialTransparent);
            if (ButtonMap.TryGetValue("LeftShoulder", out var lbList) && lbList.Count > 0)
            {
                AttachRiderDecal(lbList[0], "Decal-L1.obj", MaterialDecal);
                DrawBelowTheTriggers(lbList[0]);
            }
            if (ButtonMap.TryGetValue("RightShoulder", out var rbList) && rbList.Count > 0)
            {
                AttachRiderDecal(rbList[0], "Decal-R1.obj", MaterialDecal);
                DrawBelowTheTriggers(rbList[0]);
            }
            // The Xbox emblem covers nearly the whole guide button, so it
            // rides the guide group as a COVERING rider: highlight tints
            // the emblem's own art accent while the button stays default.
            if (ButtonMap.TryGetValue("ButtonGuide", out var guideList) && guideList.Count > 0)
                AttachRiderDecal(guideList[0], "Decal-Special.obj", MaterialDecal, covering: true);

            // Static decal overlay after the opaque parts (puffed 0.22 mm
            // at export): guide logo, View/Menu/Share glyphs, top-rail
            // marks. Then the clear ABXY domes last.
            DecalOverlay = LoadModel("Decal.obj");
            ApplyMaterial(DecalOverlay, MaterialDecal);
            DefaultMaterials[DecalOverlay] = MaterialDecal;
            model3DGroup.Children.Add(DecalOverlay);

            // The clear ABXY domes, drawn last. Every colorway resolves a
            // Transparent mesh: its own, one borrowed through SharedGeometry,
            // or Carbon's for the custom shells.
            TransparentTrim = TryLoadModel("Transparent.obj");
            if (TransparentTrim != null)
            {
                ApplyMaterial(TransparentTrim, MaterialTransparent);
                DefaultMaterials[TransparentTrim] = MaterialTransparent;
                model3DGroup.Children.Add(TransparentTrim);
            }
        }

        /// <summary>Takes the letters off that a shell leaves out
        /// (<see cref="ShellCaps"/>). Some controllers have blank
        /// buttons.</summary>
        private void LeaveLettersOut(ShellDefinition shell)
        {
            int letter = ShellRegions.IndexOfLetterA;
            foreach (string button in new[] { "ButtonA", "ButtonB", "ButtonX", "ButtonY" })
            {
                if (!ShellRegions.LeavesOut(shell, letter++) || !ButtonMap.TryGetValue(button, out var groups)) continue;
                foreach (var group in groups)
                    foreach (var child in group.Children)
                        if (child is GeometryModel3D { Geometry: MeshGeometry3D mesh } part)
                        {
                            // Every model shares the file's mesh, so this one
                            // gets a mesh of its own over the same corners.
                            var cap = new MeshGeometry3D
                            {
                                Positions = mesh.Positions,
                                Normals = mesh.Normals,
                                TextureCoordinates = mesh.TextureCoordinates,
                                TriangleIndices = new Int32Collection(mesh.TriangleIndices.Take(ShellCaps.Triangles * 3)),
                            };
                            cap.Freeze();
                            part.Geometry = cap;
                        }
            }
        }

        /// <summary>Puts a bumper into the scene once more, without its
        /// sheet and before everything else. Seen from the front its sheet
        /// stands before the trigger, which is drawn first for that reason
        /// (<see cref="ControllerModelBase.AttachRiderDecal"/>). From behind
        /// the trigger's sheet stands before the bumper, which has to be
        /// there by then. Both groups hold the same mesh, so the one drawn
        /// later covers the other, and a bumper lit on the page is lit in
        /// both.</summary>
        private void DrawBelowTheTriggers(Model3DGroup bumper)
        {
            var below = new Model3DGroup();
            foreach (var part in bumper.Children)
                if (part is GeometryModel3D mesh && !RiderDecals.Contains(mesh)) below.Children.Add(mesh);
            model3DGroup.Children.Insert(0, below);
        }

        /// <summary>Real-world scale mesh (155.3 mm body width); 1.0
        /// keeps the tall bumper fins inside the shared framing.</summary>
        public override double ModelScale => 1.0;
    }
}
