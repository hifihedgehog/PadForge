// 3D controller model system adapted from Handheld Companion
// https://github.com/Valkirie/HandheldCompanion
// Copyright (c) CasperH2O, Lesueur Benjamin, trippyone
// Licensed under CC BY-NC-SA 4.0
//
// Modifications for PadForge: PadSetting-based button mapping,
// embedded resource loading, click-to-record hit testing.
//
// The mesh came without the words on the shell, with letters in the color
// of their own ground and with BACK and START in the wrong place.
// tools/xbox_360_signs.py makes those parts, measured in photos of the
// real controller.

using System.Windows.Media;
using System.Windows.Media.Media3D;
using PadForge.Common.Shells;

namespace PadForge.Models3D
{
    /// <summary>
    /// Xbox 360 controller model, the white one. Adapted from Handheld
    /// Companion's ModelXBOX360.
    /// </summary>
    public class ControllerModelXbox360 : ControllerModelBase
    {
        // Xbox 360–specific mesh groups
        private readonly Model3DGroup MainBodyCharger;
        private readonly Model3DGroup SpecialRing;
        private readonly Model3DGroup SpecialLED;
        private readonly Model3DGroup LeftShoulderBottom;
        private readonly Model3DGroup RightShoulderBottom;

        private readonly Model3DGroup B1Button;
        private readonly Model3DGroup B2Button;
        private readonly Model3DGroup B3Button;
        private readonly Model3DGroup B4Button;

        public ControllerModelXbox360(ShellLook shell = null) : base("XBOX360", null, shell)
        {
            // ── Rotation points ─────────────────────────
            JoystickRotationPointCenterLeftMillimeter = new Vector3D(-42.231f, -6.10f, 21.436f);
            JoystickRotationPointCenterRightMillimeter = new Vector3D(21.013f, -6.1f, -3.559f);
            JoystickMaxAngleDeg = 19.0f;

            ShoulderTriggerRotationPointCenterLeftMillimeter = new Vector3D(-44.668f, 3.087f, 39.705);
            ShoulderTriggerRotationPointCenterRightMillimeter = new Vector3D(44.668f, 3.087f, 39.705);
            TriggerMaxAngleDeg = 16.0f;

            // ── Load Xbox 360–specific meshes ───────────
            MainBodyCharger = LoadModel("MainBody-Charger.obj");
            SpecialRing = LoadModel("SpecialRing.obj");
            SpecialLED = LoadModel("SpecialLED.obj");
            LeftShoulderBottom = LoadModel("LeftShoulderBottom.obj");
            RightShoulderBottom = LoadModel("RightShoulderBottom.obj");

            B1Button = LoadModel("B1Button.obj");
            B2Button = LoadModel("B2Button.obj");
            B3Button = LoadModel("B3Button.obj");
            B4Button = LoadModel("B4Button.obj");

            model3DGroup.Children.Add(MainBodyCharger);
            model3DGroup.Children.Add(SpecialRing);
            model3DGroup.Children.Add(SpecialLED);
            model3DGroup.Children.Add(LeftShoulderBottom);
            model3DGroup.Children.Add(RightShoulderBottom);

            // ── Materials ───────────────────────────────
            // The shell, the bumpers, the triggers and the two small buttons
            // are one white. The sticks, the directional pad and the lower
            // part of the shell are gray, the soft sticks a little darker.
            var white = Mat("#E4E5E2");
            var gray = Mat("#6E7371");
            var padGray = Mat("#707572");
            var stickGray = Mat("#5C6260");
            var black = Mat("#1C1D1F");

            // What is sunk into the white: this view casts no shadows, so
            // a sunken letter takes the tone its shadow has on the real one.
            var sunk = Mat("#A1A29F");

            foreach (Model3DGroup child in model3DGroup.Children)
                Paint(child, gray);
            foreach (var part in new[] { MainBody, LeftMotor, RightMotor, LeftShoulderBottom, RightShoulderBottom, LeftShoulderTrigger, RightShoulderTrigger })
                Paint(part, white);
            foreach (var part in new[] { LeftThumb, LeftThumbRing, RightThumb, RightThumbRing })
                Paint(part, stickGray);
            foreach (var target in new[] { "DPadUp", "DPadDown", "DPadLeft", "DPadRight" })
                PaintTarget(target, padGray);
            foreach (var target in new[] { "LeftShoulder", "RightShoulder", "ButtonBack", "ButtonStart" })
                PaintTarget(target, white);

            PaintTarget("ButtonGuide", Mat("#D2D3D3"));
            Paint(SpecialLED, Mat("#6FA02C"));
            Paint(SpecialRing, black);

            // One quarter of the ring is lit, as it is for the first player.
            AddCosmetic("SpecialRingLit.obj", Mat("#35D050"));

            // BACK, START and the numbers around the ring, and the step that
            // joins the ring with the two small buttons. Then the dark gaps
            // around the buttons and the directional pad.
            AddCosmetic("ShellSigns.obj", sunk);
            AddCosmetic("ButtonGaps.obj", black);
            AddRiderTo("ButtonBack", "BackIcon.obj", sunk);
            AddRiderTo("ButtonStart", "StartIcon.obj", sunk);

            // Each letter is a bold block that stands on the floor of a clear
            // cap. The caps come last, since what light passes through has
            // to be drawn after what lies below it.
            var letters = new[]
            {
                (Button: "ButtonA", Sign: "B1-Symbol.obj", Cap: B1Button, Floor: "#5E9C08", Letter: "#A8CF50"),
                (Button: "ButtonB", Sign: "B2-Symbol.obj", Cap: B2Button, Floor: "#DC1A0A", Letter: "#FF7E5C"),
                (Button: "ButtonX", Sign: "B3-Symbol.obj", Cap: B3Button, Floor: "#1160CC", Letter: "#70AEF2"),
                (Button: "ButtonY", Sign: "B4-Symbol.obj", Cap: B4Button, Floor: "#F79E08", Letter: "#FFDC5A"),
            };
            foreach (var letter in letters)
            {
                PaintTarget(letter.Button, Mat(letter.Floor));
                AddRiderTo(letter.Button, letter.Sign, Mat(letter.Letter));
            }
            foreach (var letter in letters)
                AddClearCap(letter.Button, letter.Cap, letter.Floor);

            DrawAccentHighlights();
        }

        /// <summary>The clear plastic over a letter, lightly tinted. It
        /// lights with its button and takes the click for it.</summary>
        private void AddClearCap(string padSettingName, Model3DGroup cap, string tint)
        {
            var clear = (Color)ColorConverter.ConvertFromString(tint);
            clear.A = 60;
            RegisterButton(padSettingName, cap);
            Paint(cap, AddGloss(new DiffuseMaterial(new SolidColorBrush(clear)), 0.60, 40.0));
            model3DGroup.Children.Add(cap);
        }

        /// <summary>A sign that lights with its button. A click on it goes
        /// to the button behind it.</summary>
        private void AddRiderTo(string padSettingName, string filename, Material material)
        {
            var rider = LoadModel(filename);
            Paint(rider, material);
            model3DGroup.Children.Add(rider);
            ButtonMap[padSettingName].Add(rider);
        }

        private void AddCosmetic(string filename, Material material)
        {
            var part = LoadModel(filename);
            Paint(part, material);
            model3DGroup.Children.Add(part);
        }

        private static Material Mat(string hex) =>
            new DiffuseMaterial(new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex)));
    }
}
