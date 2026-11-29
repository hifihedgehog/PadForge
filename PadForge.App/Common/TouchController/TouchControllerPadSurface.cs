using System.Collections.Generic;
using PadForge.Engine;

namespace PadForge.Common.TouchController
{
    /// <summary>The Touch Controller device's surface for a pad (#599):
    /// exactly the axes, buttons, hat and touchpad the pad's controls
    /// provide. A stick drives its code's axis and the next, a trigger its
    /// code's axis, a button its code's slot, a D-pad the hat and a touch
    /// area the touchpad. TouchControllerPadRules keeps each code inside what this
    /// surface carries.</summary>
    public static class TouchControllerPadSurface
    {
        public static TouchControllerSurface Of(TouchControllerPad pad)
        {
            if (pad == null) return TouchControllerSurface.Empty;
            var sticks = new List<int>();
            var slides = new List<int>();
            var buttons = new List<int>();
            bool pov = false, touch = false;
            foreach (var w in pad.Controls)
            {
                switch (w.Kind)
                {
                    case TouchControllerControlKinds.Stick:
                        sticks.Add(w.Code);
                        sticks.Add(w.Code + 1);
                        break;
                    case TouchControllerControlKinds.Slider:
                        slides.Add(w.Code);
                        break;
                    case TouchControllerControlKinds.Button:
                        buttons.Add(w.Code);
                        break;
                    case TouchControllerControlKinds.Dpad:
                        pov = true;
                        break;
                    case TouchControllerControlKinds.Touch:
                        touch = true;
                        break;
                }
            }
            return TouchControllerSurface.Of(sticks, slides, buttons, pov, touch);
        }
    }
}
