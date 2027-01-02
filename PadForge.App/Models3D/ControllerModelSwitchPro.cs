// 3D controller model system adapted from Handheld Companion
// https://github.com/Valkirie/HandheldCompanion
// Copyright (c) CasperH2O, Lesueur Benjamin, trippyone
// Licensed under CC BY-NC-SA 4.0
//
// The parts of this model are PadForge's own. tools/switch_pro_model.py builds
// them in real millimeters, from the views and sections in Nintendo's patent
// US 11,400,365 B2 and from measured photos.

using System.Windows.Media;
using System.Windows.Media.Media3D;
using PadForge.Common.Shells;

namespace PadForge.Models3D
{
    /// <summary>
    /// Nintendo Switch Pro Controller model, the first one (HAC-013, 2017).
    /// It has no C button and no buttons on its back, which came with the
    /// Switch 2 Pro Controller (<see cref="ControllerModelSwitch2Pro"/>).
    /// The files B1 to B4 are A, B, X and Y as Nintendo letters them: wire
    /// button 1 is A, which is "ButtonA" in the preview, and B1.obj is the
    /// button on the right.
    /// </summary>
    public class ControllerModelSwitchPro : ControllerModelBase
    {
        private readonly Model3DGroup Capture;
        private readonly Model3DGroup LED1, LED2, LED3, LED4;
        private readonly Model3DGroup ChargeLamp;
        private readonly Model3DGroup TopPiece, LampWindow;
        private readonly Model3DGroup InnerLiner;

        public ControllerModelSwitchPro(ShellLook shell = null) : base("SwitchPro", null, shell)
        {
            var MaterialTextured = LoadTexturedMaterial("SwitchPro_Diffuse.png");
            var MaterialLEDOff = Print("#2C2D30");
            var MaterialSeam = Print("#08080A");

            // Player-1 LED uses the app accent brush, like DualSense.
            Brush accentBrush;
            try { accentBrush = (Brush)System.Windows.Application.Current.Resources["AccentButtonBackground"]; }
            catch { accentBrush = new SolidColorBrush(Color.FromRgb(0x21, 0x96, 0xF3)); }
            var MaterialLEDOn = new DiffuseMaterial(accentBrush);

            // ── Rotation points ─────────────────────────
            // The points the sticks turn about, and the axes ZL and ZR hang
            // on. Pulled by 6 degrees, the caps come as near as half a
            // millimeter to the slope of the shell behind them.
            JoystickRotationPointCenterLeftMillimeter  = new Vector3D(-42.05f, -8.6f, 21.1f);
            JoystickRotationPointCenterRightMillimeter = new Vector3D( 20.0f,  -8.6f,  0.1f);
            JoystickMaxAngleDeg = 14.0f;

            ShoulderTriggerRotationPointCenterLeftMillimeter  = new Vector3D(-42.8f, -2.0f, 38.0f);
            ShoulderTriggerRotationPointCenterRightMillimeter = new Vector3D( 42.8f, -2.0f, 38.0f);
            TriggerMaxAngleDeg = 6.0f;

            // Capture is a real input on the raw surface (wire button 13,
            // preview name "ButtonShare", the same grammar slot Xbox
            // Series Share rides), so it registers as a button.
            Capture = LoadModel("Capture.obj");
            RegisterButton("ButtonShare", Capture);
            model3DGroup.Children.Add(Capture);

            // The rings the sticks stand in, the ring of light around Home,
            // the black piece along the top edge with the port, the pairing
            // button in it and the window of the lamps are parts without an
            // input of their own.
            TopPiece = LoadModel("TopPiece.obj");
            LampWindow = LoadModel("LampWindow.obj");
            model3DGroup.Children.Add(LoadModel("StickRings.obj"));
            model3DGroup.Children.Add(LoadModel("HomeRing.obj"));
            model3DGroup.Children.Add(TopPiece);
            model3DGroup.Children.Add(LoadModel("SyncButton.obj"));
            model3DGroup.Children.Add(LampWindow);

            // The dark body inside, which closes every gap between the parts.
            InnerLiner = LoadModel("InnerLiner.obj");
            model3DGroup.Children.Add(InnerLiner);

            LED1 = LoadModel("LED1.obj");
            LED2 = LoadModel("LED2.obj");
            LED3 = LoadModel("LED3.obj");
            LED4 = LoadModel("LED4.obj");
            ChargeLamp = LoadModel("ChargeLamp.obj");
            model3DGroup.Children.Add(LED1);
            model3DGroup.Children.Add(LED2);
            model3DGroup.Children.Add(LED3);
            model3DGroup.Children.Add(LED4);
            model3DGroup.Children.Add(ChargeLamp);

            // ── Materials ───────────────────────────────
            // The lamps and the body inside have a color each. Every other
            // part reads from the atlas.
            Paint(LED1, MaterialLEDOn);
            Paint(LED2, MaterialLEDOff);
            Paint(LED3, MaterialLEDOff);
            Paint(LED4, MaterialLEDOff);
            Paint(ChargeLamp, MaterialLEDOff);
            Paint(InnerLiner, MaterialSeam);
            // The top piece shines a little. The necks of the sticks and the
            // window of the lamps are polished.
            var MaterialPolished = AddGloss(MaterialTextured, 0.45, 60.0);
            Paint(TopPiece, AddGloss(MaterialTextured, 0.10, 18.0));
            Paint(LeftThumb, MaterialPolished);
            Paint(RightThumb, MaterialPolished);
            Paint(LampWindow, MaterialPolished);
            foreach (var child in model3DGroup.Children)
                if (child is Model3DGroup group && !DefaultMaterials.ContainsKey(group))
                    Paint(group, MaterialTextured);

            DrawAccentHighlights();

            // ── Printed signs ───────────────────────────
            // What is printed on the shell, the letters on A, B, X and Y and
            // the arrows of the directional pad are meshes of their own,
            // because the atlas has only a few texels for a letter's stroke.
            // Each goes inside its part's group after the material pass: a
            // letter takes its button's clicks and leaves with its color
            // while the button is lit, and the print on the shell belongs to
            // the shell, which takes no click.
            AttachRiderDecal(MainBody, "Logo.obj", Print("#1A1A1B"));
            AttachRiderDecal(MainBody, "BackPrint.obj", Print("#2B2C2E"));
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

        /// <summary>The mesh is real-world scale, 152 mm wide, which is the
        /// width every controller of this size is shown at.</summary>
        public override double ModelScale => 1.0;
    }
}
