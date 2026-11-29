using System.Collections.Generic;
using PadForge.Engine;

namespace PadForge.Common.CustomPads
{
    /// <summary>The Touch Controller device's surface for a pad (#599):
    /// exactly the axes, buttons, hat and touchpad the pad's controls
    /// provide. A stick drives its code's axis and the next, a trigger its
    /// code's axis, a button its code's slot, a D-pad the hat and a touch
    /// area the touchpad. CustomPadRules keeps each code inside what this
    /// surface carries.</summary>
    public static class CustomPadSurface
    {
        public static TouchControllerSurface Of(CustomPad pad)
        {
            if (pad == null) return TouchControllerSurface.Empty;
            var sticks = new List<int>();
            var slides = new List<int>();
            var buttons = new List<int>();
            bool pov = false, touch = false;
            foreach (var w in pad.Widgets)
            {
                switch (w.Kind)
                {
                    case CustomPadKinds.Stick:
                        sticks.Add(w.Code);
                        sticks.Add(w.Code + 1);
                        break;
                    case CustomPadKinds.Slider:
                        slides.Add(w.Code);
                        break;
                    case CustomPadKinds.Button:
                        buttons.Add(w.Code);
                        break;
                    case CustomPadKinds.Dpad:
                        pov = true;
                        break;
                    case CustomPadKinds.Touch:
                        touch = true;
                        break;
                }
            }
            return TouchControllerSurface.Of(sticks, slides, buttons, pov, touch);
        }
    }
}
