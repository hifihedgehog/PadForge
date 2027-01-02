using System.Collections.Generic;

namespace PadForge.Models2D
{
    /// <summary>
    /// WLG, the finish by Yuriy (KLAVIATURKIN) from ForgePlay (#555) that the
    /// web controller's pages have for three controllers, and no view of the
    /// program. Its pictures are drawn over those of the asset pack, which the
    /// three controllers had until January 2027. So they come with the size
    /// and the places of that art, and every picture of the finish is its own.
    /// </summary>
    internal static class WlgLayouts
    {
        /// <summary>What WLG is called in an address, and the name on the
        /// pages.</summary>
        internal const string Id = "WLG";

        /// <summary>The pictures of one controller in WLG: the controller,
        /// the size the places are given in, how far a stick's cap shifts at
        /// full tilt, and what lies on the controller.</summary>
        internal sealed record Layout(string BasePath, int Width, int Height, double StickTravel, OverlayElement[] Overlays);

        /// <summary>By the folder of the controller's 2D art.</summary>
        internal static readonly IReadOnlyDictionary<string, Layout> ByFolder = new Dictionary<string, Layout>
        {
            ["XBOX360"] = new("2DModels/XBOX360/XB360_base_WLG.png", 1545, 955, 30, new OverlayElement[]
            {
                new("XB360_LeftTrigger_Active_WLG.png", "LeftTrigger", OverlayElementType.Trigger, 280, 0, 137, 144),
                new("XB360_LeftTrigger_WLG.png", "LeftTriggerBase", OverlayElementType.TriggerBase, 280, 0, 137, 144),
                new("XB360_RightTrigger_Active_WLG.png", "RightTrigger", OverlayElementType.Trigger, 1153, 2, 137, 141),
                new("XB360_RightTrigger_WLG.png", "RightTriggerBase", OverlayElementType.TriggerBase, 1153, 2, 137, 141),
                new("XB360_A_Button_WLG.png", "ButtonA", OverlayElementType.Button, 1178, 528, 127, 106),
                new("XB360_B_Button_WLG.png", "ButtonB", OverlayElementType.Button, 1312, 415, 122, 115),
                new("XB360_X_Button_WLG.png", "ButtonX", OverlayElementType.Button, 1058, 423, 126, 113),
                new("XB360_Y_Button_WLG.png", "ButtonY", OverlayElementType.Button, 1190, 314, 129, 118),
                new("XB360_LeftBumper_Active_WLG.png", "LeftShoulder", OverlayElementType.Button, 138, 134, 312, 141),
                new("XB360_RightBumper_Active_WLG.png", "RightShoulder", OverlayElementType.Button, 1125, 131, 285, 141),
                new("XB360_BackButton_WLG.png", "ButtonBack", OverlayElementType.Button, 557, 452, 92, 65),
                new("XB360_StartButton_WLG.png", "ButtonStart", OverlayElementType.Button, 899, 452, 92, 65),
                new("XB360_GuideButton_WLG.png", "ButtonGuide", OverlayElementType.Button, 689, 414, 171, 139),
                new("XB360_LeftStick_WLG.png", "LeftThumbRing", OverlayElementType.StickRing, 204, 448, 185, 165),
                new("XB360_RightStick_WLG.png", "RightThumbRing", OverlayElementType.StickRing, 908, 684, 180, 160),
                new("XB360_LeftStick_Click_WLG.png", "LeftThumbButton", OverlayElementType.StickClick, 204, 448, 185, 165),
                new("XB360_RightStick_Click_WLG.png", "RightThumbButton", OverlayElementType.StickClick, 908, 684, 180, 160),
                new("XB360_D-PAD_Up_WLG.png", "DPadUp", OverlayElementType.Button, 482, 610, 110, 122),
                new("XB360_D-PAD_Down_WLG.png", "DPadDown", OverlayElementType.Button, 482, 720, 110, 112),
                new("XB360_D-PAD_Left_WLG.png", "DPadLeft", OverlayElementType.Button, 410, 672, 134, 105),
                new("XB360_D-PAD_Right_WLG.png", "DPadRight", OverlayElementType.Button, 530, 672, 135, 105),
            }),
            ["DualSense"] = new("2DModels/DualSense/DualSense_base_WLG.png", 1467, 816, 25, new OverlayElement[]
            {
                new("DualSense_L2-Active_WLG.png", "LeftTrigger", OverlayElementType.Trigger, 170, 1, 201, 152),
                new("DualSense_L2_WLG.png", "LeftTriggerBase", OverlayElementType.TriggerBase, 170, 1, 201, 152),
                new("DualSense_R2-Active_WLG.png", "RightTrigger", OverlayElementType.Trigger, 1098, 0, 197, 149),
                new("DualSense_R2_WLG.png", "RightTriggerBase", OverlayElementType.TriggerBase, 1098, 0, 197, 149),
                new("DualSense_Cross_WLG.png", "ButtonA", OverlayElementType.Button, 1154, 478, 97, 84),
                new("DualSense_Circle_WLG.png", "ButtonB", OverlayElementType.Button, 1268, 380, 98, 93),
                new("DualSense_Square_WLG.png", "ButtonX", OverlayElementType.Button, 1046, 386, 99, 89),
                new("DualSense_Triangle_WLG.png", "ButtonY", OverlayElementType.Button, 1159, 289, 100, 95),
                new("DualSense_D-PAD_Up_WLG.png", "DPadUp", OverlayElementType.Button, 217, 320, 86, 98),
                new("DualSense_D-PAD_Down_WLG.png", "DPadDown", OverlayElementType.Button, 218, 441, 86, 95),
                new("DualSense_D-PAD_Left_WLG.png", "DPadLeft", OverlayElementType.Button, 135, 390, 104, 80),
                new("DualSense_D-PAD_Right_WLG.png", "DPadRight", OverlayElementType.Button, 282, 390, 105, 80),
                new("DualSense_L1-Active_WLG.png", "LeftShoulder", OverlayElementType.Button, 156, 85, 210, 124),
                new("DualSense_R1-Active_WLG.png", "RightShoulder", OverlayElementType.Button, 1100, 85, 210, 124),
                new("DualSense_Create_Button_WLG.png", "ButtonBack", OverlayElementType.Button, 354, 258, 47, 63),
                new("DualSense_Option_Button_WLG.png", "ButtonStart", OverlayElementType.Button, 1068, 258, 47, 63),
                new("DualSense_Home_Button_WLG.png", "ButtonGuide", OverlayElementType.Button, 690, 547, 93, 51),
                new("DualSense_Mute_Button_WLG.png", "ButtonMute", OverlayElementType.Button, 696, 624, 81, 13),
                new("DualSense_LeftAnalogStick_WLG.png", "LeftThumbRing", OverlayElementType.StickRing, 406, 560, 175, 148),
                new("DualSense_RightAnalogStick_WLG.png", "RightThumbRing", OverlayElementType.StickRing, 888, 561, 175, 148),
                new("DualSense_AnalogStick_Click_WLG.png", "LeftThumbButton", OverlayElementType.StickClick, 408, 560, 171, 148),
                new("DualSense_AnalogStick_Click_WLG.png", "RightThumbButton", OverlayElementType.StickClick, 890, 561, 171, 148),
                new("", "TouchpadClick", OverlayElementType.Button, 423, 160, 621, 322),
                new("", "Touchpad", OverlayElementType.Touchpad, 484, 220, 499, 220),
            }),
            ["XBOXSERIES"] = new("2DModels/XBOXSERIES/XBSeries_base_WLG.png", 1534, 954, 30, new OverlayElement[]
            {
                new("XBSeries_LeftTrigger_Active_WLG.png", "LeftTrigger", OverlayElementType.Trigger, 222, 0, 166, 129),
                new("XBSeries_LeftTrigger_WLG.png", "LeftTriggerBase", OverlayElementType.TriggerBase, 222, 0, 166, 129),
                new("XBSeries_RightTrigger_Active_WLG.png", "RightTrigger", OverlayElementType.Trigger, 1134, 0, 164, 114),
                new("XBSeries_RightTrigger_WLG.png", "RightTriggerBase", OverlayElementType.TriggerBase, 1134, 0, 164, 114),
                new("XBSeries_A_Button_WLG.png", "ButtonA", OverlayElementType.Button, 1122, 461, 109, 106),
                new("XBSeries_B_Button_WLG.png", "ButtonB", OverlayElementType.Button, 1230, 353, 112, 107),
                new("XBSeries_X_Button_WLG.png", "ButtonX", OverlayElementType.Button, 1013, 364, 114, 108),
                new("XBSeries_Y_Button_WLG.png", "ButtonY", OverlayElementType.Button, 1123, 256, 118, 110),
                new("XBSeries_LeftBumper_Active_WLG.png", "LeftShoulder", OverlayElementType.Button, 190, 59, 360, 124),
                new("XBSeries_RightBumper_Active_WLG.png", "RightShoulder", OverlayElementType.Button, 983, 59, 360, 123),
                new("XBSeries_MenuButton_WLG.png", "ButtonStart", OverlayElementType.Button, 846, 385, 76, 70),
                new("XBSeries_ViewButton_WLG.png", "ButtonBack", OverlayElementType.Button, 612, 385, 76, 70),
                new("XBSeries_HomeButton_WLG.png", "ButtonGuide", OverlayElementType.Button, 701, 204, 132, 125),
                new("XBSeries_LeftStick_WLG.png", "LeftThumbRing", OverlayElementType.StickRing, 264, 355, 177, 176),
                new("XBSeries_RightStick_WLG.png", "RightThumbRing", OverlayElementType.StickRing, 886, 586, 180, 170),
                new("XBSeries_LeftStick_Click_WLG.png", "LeftThumbButton", OverlayElementType.StickClick, 264, 355, 177, 176),
                new("XBSeries_RightStick_Click_WLG.png", "RightThumbButton", OverlayElementType.StickClick, 886, 586, 180, 170),
                new("XBSeries_D-PAD_Up_WLG.png", "DPadUp", OverlayElementType.Button, 520, 562, 76, 69),
                new("XBSeries_D-PAD_Down_WLG.png", "DPadDown", OverlayElementType.Button, 524, 689, 69, 69),
                new("XBSeries_D-PAD_Left_WLG.png", "DPadLeft", OverlayElementType.Button, 443, 628, 80, 63),
                new("XBSeries_D-PAD_Right_WLG.png", "DPadRight", OverlayElementType.Button, 593, 628, 80, 64),
                new("XBSeries_ShareButton_WLG.png", "ButtonShare", OverlayElementType.Button, 722, 479, 87, 49),
            }),
        };
    }
}
