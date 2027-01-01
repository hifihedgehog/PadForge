"""Put the Steam logo on the 2015 Steam Controller's Steam button.

Usage:
    pip install numpy pymupdf shapely
    python tools/steam_controller_2015_logo.py
    (reads the 2026 controller's reference drawing, as
     steam_controller_2026_signs.py does)

Run it after steam_controller_2015_mesh.py, which writes the film it works
on.

Valve's 2015 CAD carries the film on the button (SteamButton_Label) and not
what is printed on it, so the button had a plain dark face. The logo is the
one on the 2026 controller, and the drawing of that one has its outline.
Laid over Valve's front picture of the 2015 controller
(store.steampowered.com/app/353370) the two agree to the pixel but for the
end of the arm, which the older button cuts off along a circle around its
middle.

The numbers below come from that picture, read through a camera fitted to
the A, B, X, Y and arrow signs, whose shapes the 2015 CAD gives. The round
opening in the shell checks the camera: it comes out 71.3 by 73.8 pixels,
and the picture shows 71.4 by 73.7.
"""
import os

import numpy as np
import shapely

import steam_controller_2026_signs as signs

MODELS = os.path.join(signs.PROJ_ROOT, "PadForge.App", "3DModels", "SteamController")

BUTTON = (0.0, 12.18)       # the button's middle, in the model's x and z
SIZE = 1.252                # the logo here against the one on the 2026 button
DISC = (1.77, 13.61)        # the middle of the disc in the logo's large ring
REACH = 5.14                # the circle that ends the arm, in mm


def main():
    import fitz
    front = signs.register(fitz.open(signs.PDF), signs.FRONT)
    logo = signs.on_part(front, "Special.obj", signs.FRONT)
    disc = np.array(min(logo.geoms, key=lambda g: g.area).centroid.coords[0])
    logo = shapely.transform(logo, lambda c: (c - disc) * SIZE + DISC)
    logo = logo.intersection(shapely.Point(BUTTON).buffer(REACH, quad_segs=32))

    p, n = signs.printed("SpecialIcon.obj", logo, signs.FRONT, "SteamLogo.obj", MODELS)
    count = signs.save("SteamLogo.obj", p, n, [
        "SteamLogo.obj", "Valve Steam Controller (2015) CAD, CC BY-NC-SA 4.0",
        "Printed on SpecialIcon.obj, by tools/steam_controller_2015_logo.py"], MODELS)
    x0, y0, x1, y1 = logo.bounds
    print(f"  SteamLogo.obj  {x1 - x0:.2f} x {y1 - y0:.2f} mm  {logo.area:.2f} mm2  {count:,} tris  on SpecialIcon.obj")


if __name__ == "__main__":
    main()
