"""Give the DualShock 3 model its crisp signs, its real keys and its label.

Usage:
    pip install numpy pillow shapely
    python tools/dualshock3_signs.py FORMER
    (FORMER is a folder with the files tools/dualshock3_mesh.py writes)

Run it after dualshock3_mesh.py. It reads every mesh and the picture from
FORMER and writes the changed ones into PadForge.App/3DModels/DS3.

What the bought model lacked. Its one picture has 8 points for a
millimeter, so SONY, SELECT, START, the PS sign and the four symbols were
blurred, and the symbols were too heavy. Its directional keys looked like
worn metal, in fields as dark as the gaps around them. The field for the
label on the back was empty. Its round parts showed corners.

Where the numbers come from. The places and sizes on the front were
measured in a photo taken straight from the front, through a camera fitted
to the corners of the two crosses, which missed them by 0.1 mm. The outlines
of SONY and of the PS sign were traced in the pictures of the DualSense and
the DualShock 4 models, where both are large. The words, the marks and the
place of each line on the label were measured in a photo of the back of a
black CECHZC2U. The serial number and its bars are left out, so the strip
that carries them is blank.

Signs. A sign is cut out of its own part's mesh and raised 0.08 mm along
the surface, the way steam_controller_2026_signs.py does it, so it follows
the surface. The places the signs had in the picture are painted over.

Keys. A directional key, SELECT and START are walls that lean in, a round
edge and a flat top. The tops of the directional keys sink toward the
middle of the cross. The gap around each key is painted on the shell.

Round outlines. A side of a triangle whose corners' normals say that the
surface bends there is cut in the middle, and the middle moves out onto the
curve. Both triangles at a side get the same point, so nothing gapes. The
sides that bend most are cut first, until the count of triangles is used
up. The two fields around the keys stay flat.

The picture. The layout stays as it was. Painted are the two fields with
their four engraved triangles, the gaps, the tops of the keys and of the
round buttons, the grain of the stick caps, and the front walls of L1 and
R1, which had stripes.
"""
import os
import sys

import numpy as np
import shapely
from PIL import Image, ImageDraw, ImageFont
from shapely.affinity import scale, translate
from shapely.geometry import LineString, Point, Polygon, box
from shapely.ops import unary_union

import steam_controller_2026_signs as signs

OUT = os.path.join(signs.PROJ_ROOT, "PadForge.App", "3DModels", "DS3")
CREDIT = ("Sony PlayStation DualShock 3 by 3doverstock, CGTrader Royalty Free License",
          "Changed by tools/dualshock3_signs.py")
FRONT = dict(axes=((1, 0, 0), (0, 0, 1)), viewer=(0, -1, 0))

ROOM = 4100                 # triangles that may be added for round outlines
ATLAS = 2048                # points on a side of the picture

# ----------------------------------------------------------------------
#  Measured, in millimeters. x runs to the right and z toward the top edge.
# ----------------------------------------------------------------------

CROSS = (-46.62, 11.82)     # the middle of the directional keys
# The hole of the key that points up, from that middle: half its width, where
# its side walls begin, its tip, its far side, and its round corners.
HOLE = dict(half=4.92, wall=6.2, tip=0.8, far=13.2, corner=1.6, point=3.0)
# A key in its hole: the gap at its foot, how far its walls lean in, its round
# edge, its height, and how much its top sinks toward the middle.
KEY = dict(gap=0.38, taper=0.62, soft=0.42, high=2.81, lean=0.082)
TURNS = {"DPadUp": 0, "DPadLeft": 90, "DPadDown": 180, "DPadRight": -90}

# SELECT and START: the hole's corners and their radius, then the key's.
SMALL = {
    "Back": (((-18.44, 8.85), (-9.96, 8.85), (-9.96, 14.53), (-18.44, 14.53)), 0.95,
             ((-17.62, 9.74), (-10.78, 9.74), (-10.78, 13.64), (-17.62, 13.64)), 0.55),
    "Start": (((9.37, 8.11), (22.1, 11.69), (9.37, 15.27)), 1.2,
              ((10.25, 9.33), (17.84, 11.2), (17.84, 12.18), (10.25, 14.05)), 0.4),
}
SMALL_KEY = dict(out=0.25, taper=0.25, soft=0.28, high=1.7)

# The arms of the two crosses: left, bottom, right, top.
FIELDS = (((-65.9, 4.3, -27.1, 19.4), (-53.9, -6.9, -39.2, 30.9)),
          ((25.7, 4.3, 66.7, 19.4), (38.3, -7.6, 54.0, 31.5)))
# The triangles engraved beside the keys: the side toward the key, then the tip.
ENGRAVED = (((-48.86, 26.73), (-43.88, 26.73), (-46.41, 28.77)),
            ((-61.52, 14.32), (-61.57, 9.37), (-63.75, 11.84)),
            ((-31.37, 14.19), (-31.31, 9.32), (-29.13, 11.76)),
            ((-49.07, -2.99), (-44.08, -2.99), (-46.59, -5.19)))
GROOVE = 0.28               # how wide the line of such a triangle is

# The words: left, right, top and bottom of their letters, and each letter's
# place as a share of the word.
WORDS = (
    ("SELECT", (-20.55, -8.10, 18.20, 16.05),
     ((0.0, 0.156), (0.187, 0.322), (0.353, 0.481), (0.504, 0.638), (0.660, 0.834), (0.845, 1.0))),
    ("START", (8.78, 18.82, 18.25, 16.10),
     ((0.0, 0.186), (0.198, 0.383), (0.381, 0.596), (0.618, 0.805), (0.815, 1.0))),
)
STROKE = 0.16               # a letter's line, as a share of its height

# Tones of the picture, from 0 to 255.
FIELD, GAP, RIM = 30, 7, 50         # the fields, the gaps in them, and their edges that catch light
WALL, KEY_TOP, SMALL_TOP = 26, 46, 41
ROUND = 40                  # the round buttons
RUBBER = 0.08               # how strong the grain of the stick caps is

PS_PLACE = (-0.06, 2.75, 6.96)      # the PS sign: its middle and its width

# The outline of SONY where the shell carries it, letter by letter: its edge,
# then its hole.
SONY = (
    (((-11.95, 27.34), (-12.46, 27.23), (-12.93, 27.05), (-13.26, 26.85), (-13.55, 26.55),
      (-13.69, 26.26), (-13.75, 25.87), (-13.7, 25.54), (-13.55, 25.25), (-13.26, 24.99),
      (-12.7, 24.75), (-12.09, 24.62), (-10.21, 24.31), (-9.7, 24.17), (-9.52, 24.05),
      (-9.45, 23.95), (-9.46, 23.67), (-9.65, 23.46), (-10.07, 23.31), (-10.4, 23.26),
      (-10.87, 23.25), (-11.52, 23.31), (-12.04, 23.46), (-12.51, 23.71), (-12.84, 24),
      (-12.95, 24.15), (-13.06, 24.39), (-13.12, 24.44), (-13.68, 24.44), (-13.73, 24.39),
      (-13.73, 22.79), (-13.68, 22.77), (-13.02, 22.77), (-12.94, 23.04), (-12.84, 23.11),
      (-12.27, 22.88), (-11.52, 22.69), (-10.96, 22.63), (-10.21, 22.64), (-9.6, 22.73),
      (-9.23, 22.84), (-8.9, 22.98), (-8.62, 23.17), (-8.42, 23.38), (-8.27, 23.62),
      (-8.18, 23.91), (-8.17, 24.1), (-8.18, 24.34), (-8.28, 24.63), (-8.43, 24.82),
      (-8.62, 24.98), (-8.95, 25.17), (-9.56, 25.37), (-10.31, 25.51), (-11.48, 25.66),
      (-11.99, 25.77), (-12.37, 25.94), (-12.48, 26.07), (-12.53, 26.21), (-12.49, 26.36),
      (-12.41, 26.45), (-12.09, 26.66), (-11.76, 26.75), (-11.43, 26.8), (-10.87, 26.8),
      (-10.26, 26.66), (-9.88, 26.51), (-9.65, 26.37), (-9.22, 25.97), (-9.04, 25.63),
      (-8.48, 25.63), (-8.42, 25.68), (-8.42, 27.22), (-8.48, 27.25), (-9.09, 27.25),
      (-9.12, 27.22), (-9.17, 26.98), (-9.28, 26.93), (-9.79, 27.18), (-10.35, 27.33),
      (-11.06, 27.39), (-11.52, 27.38)),),
    (((-4.68, 27.39), (-5.34, 27.28), (-5.67, 27.18), (-6.09, 27), (-6.6, 26.66),
      (-6.86, 26.4), (-7.04, 26.16), (-7.27, 25.63), (-7.33, 25.35), (-7.35, 25.01),
      (-7.33, 24.67), (-7.23, 24.29), (-7.13, 24.05), (-6.95, 23.76), (-6.56, 23.36),
      (-6.04, 23.04), (-5.48, 22.83), (-4.73, 22.69), (-4.17, 22.66), (-3.51, 22.68),
      (-2.81, 22.79), (-2.11, 23.02), (-1.54, 23.37), (-1.2, 23.71), (-1.01, 24),
      (-0.87, 24.34), (-0.78, 24.77), (-0.77, 25.3), (-0.83, 25.63), (-1.01, 26.07),
      (-1.2, 26.36), (-1.5, 26.65), (-1.82, 26.89), (-2.11, 27.04), (-2.62, 27.24),
      (-3, 27.33), (-3.65, 27.41), (-4.12, 27.43)),
     ((-4.17, 26.84), (-3.56, 26.8), (-3.23, 26.7), (-2.9, 26.51), (-2.65, 26.26),
      (-2.52, 26.07), (-2.38, 25.73), (-2.32, 25.49), (-2.27, 25.06), (-2.29, 24.72),
      (-2.37, 24.34), (-2.52, 24), (-2.74, 23.71), (-3, 23.51), (-3.32, 23.36), (-3.7, 23.27),
      (-4.12, 23.25), (-4.5, 23.27), (-4.82, 23.36), (-5.2, 23.55), (-5.43, 23.76),
      (-5.64, 24.05), (-5.77, 24.39), (-5.83, 24.63), (-5.86, 25.06), (-5.82, 25.49),
      (-5.73, 25.83), (-5.55, 26.16), (-5.34, 26.41), (-4.96, 26.66), (-4.54, 26.8))),
    (((-0.57, 27.17), (-0.57, 26.69), (-0.51, 26.66), (-0.04, 26.66), (0.19, 26.61),
      (0.31, 26.5), (0.34, 26.31), (0.33, 23.52), (0.28, 23.41), (0.14, 23.31),
      (-0.53, 23.28), (-0.57, 23.23), (-0.56, 22.75), (2.02, 22.73), (2.09, 22.75),
      (2.06, 23.29), (1.36, 23.31), (1.27, 23.37), (1.2, 23.47), (1.19, 25.78), (1.22, 25.84),
      (4.41, 22.74), (5.34, 22.73), (5.41, 22.75), (5.42, 26.45), (5.47, 26.55),
      (5.58, 26.62), (5.77, 26.66), (6.19, 26.66), (6.19, 27.21), (3.7, 27.21), (3.66, 27.18),
      (3.66, 26.68), (4.17, 26.66), (4.36, 26.62), (4.45, 26.55), (4.5, 26.45), (4.5, 24.63),
      (4.45, 24.6), (1.74, 27.2), (-0.51, 27.21)),),
    (((6.7, 27.22), (6.7, 26.69), (7.13, 26.66), (7.41, 26.56), (9.19, 24.53), (9.2, 23.67),
      (9.16, 23.47), (9.05, 23.36), (8.91, 23.33), (8.3, 23.32), (8.26, 23.28), (8.26, 22.8),
      (8.3, 22.77), (11.44, 22.77), (11.46, 22.8), (11.46, 23.28), (11.44, 23.32),
      (10.78, 23.34), (10.65, 23.38), (10.56, 23.47), (10.53, 23.62), (10.53, 24.53),
      (12.28, 26.5), (12.42, 26.61), (12.56, 26.66), (13.05, 26.69), (13.03, 27.24),
      (10.78, 27.24), (10.76, 26.69), (11.16, 26.65), (11.2, 26.55), (11.12, 26.4),
      (10.28, 25.49), (10.12, 25.42), (9.98, 25.5), (9.17, 26.4), (9.09, 26.55),
      (9.19, 26.65), (9.59, 26.69), (9.59, 27.22), (9.56, 27.25), (6.75, 27.25)),),
)

# The PS sign, one wide, around its middle.
PS_SIGN = (
    (((-0.157, -0.051), (-0.409, -0.138), (-0.461, -0.163), (-0.481, -0.175),
      (-0.494, -0.188), (-0.5, -0.209), (-0.495, -0.229), (-0.473, -0.25), (-0.441, -0.266),
      (-0.348, -0.291), (-0.276, -0.298), (-0.243, -0.298), (-0.195, -0.295),
      (-0.159, -0.288), (-0.159, -0.204), (-0.239, -0.234), (-0.284, -0.243),
      (-0.312, -0.243), (-0.336, -0.238), (-0.347, -0.233), (-0.351, -0.225),
      (-0.347, -0.217), (-0.332, -0.207), (-0.159, -0.145)),),
    (((-0.125, 0.384), (-0.125, -0.334), (0.035, -0.385), (0.037, -0.382), (0.037, 0.223),
      (0.041, 0.243), (0.051, 0.256), (0.059, 0.26), (0.071, 0.259), (0.087, 0.25),
      (0.1, 0.227), (0.102, 0.198), (0.102, -0.043), (0.119, -0.052), (0.152, -0.061),
      (0.196, -0.061), (0.212, -0.057), (0.228, -0.049), (0.244, -0.036), (0.258, -0.019),
      (0.274, 0.013), (0.282, 0.049), (0.283, 0.106), (0.278, 0.158), (0.266, 0.198),
      (0.242, 0.239), (0.208, 0.272), (0.168, 0.297), (0.099, 0.325), (-0.034, 0.365),
      (-0.118, 0.385)),),
    (((0.208, -0.092), (0.14, -0.102), (0.091, -0.115), (0.069, -0.124), (0.068, -0.217),
      (0.075, -0.218), (0.24, -0.16), (0.281, -0.15), (0.333, -0.152), (0.352, -0.16),
      (0.355, -0.164), (0.355, -0.172), (0.337, -0.185), (0.071, -0.28), (0.068, -0.285),
      (0.068, -0.37), (0.071, -0.375), (0.438, -0.242), (0.478, -0.219), (0.494, -0.203),
      (0.5, -0.192), (0.5, -0.172), (0.491, -0.156), (0.47, -0.139), (0.434, -0.122),
      (0.381, -0.106), (0.321, -0.094), (0.26, -0.09)),),
)

# The four symbols: the button they belong to and half their size.
SYMBOLS = {"B1": "cross", "B2": "circle", "B3": "square", "B4": "triangle"}
CAPS = ("Joystick-Left-Ring", "Joystick-Right-Ring")
CIRCLES = (*SYMBOLS, "Special", *CAPS)

# ----------------------------------------------------------------------
#  The label, in points of the photo from the label's upper left corner
# ----------------------------------------------------------------------

LABEL = (-19.72, 20.08, 18.52, -8.66)       # right, left, top and bottom edge on the shell, seen from behind
LABEL_CORNER = 1.3
SHEET = (1254, 866)         # the label's size in those points
LABEL_WIDTH = 1066          # and in the picture
BLACK, SILVER, STRIP = 13, 184, 204
ARIAL, ARIAL_BOLD = "arial.ttf", "arialbd.ttf"      # both come with Windows
# Font, weight added to each side of a line, top and foot of the capitals,
# then each word with its left and right end.
PRINT = (
    (ARIAL, 14, 69, 99, (("MODEL", 601, 722), ("NO.", 739, 795))),
    (ARIAL, 8, 48.5, 100, (("CECHZC2U", 818, 1206),)),
    (ARIAL_BOLD, 4, 147.5, 201.5, (("WIRELESS", 42, 414), ("CONTROLLER", 460, 952))),
    (ARIAL, 13, 222, 259, (("FCC", 40, 120), ("ID", 135, 171), (":", 181, 186), ("AK8CECHZC2", 197, 481))),
    (ARIAL, 11, 269, 307, (("IC", 41, 80), (":", 88, 93), ("409B", 103, 208), ("-", 215, 232),
                          ("CECHZC2", 237, 446), ("DC", 572, 628), ("3.7V", 650, 744), ("300mA", 817, 967))),
    (ARIAL, 10, 323, 355, (("This", 42, 114), ("class", 127, 215), ("B", 230, 251), ("digital", 265, 368),
                          ("apparatus", 383, 554), ("complies", 568, 723))),
    (ARIAL, 11, 373, 404, (("with", 42, 114), ("Canadian", 129, 295), ("ICES-003.", 316, 486))),
    (ARIAL, 11, 421, 452, (("Cet", 42, 97), ("appareil", 111, 246), ("numerique", 262, 445), ("de", 458, 498),
                          ("la", 512, 538), ("class", 552, 640), ("B", 655, 676), ("est", 689, 739))),
    (ARIAL, 11, 470, 501, (("conformeala", 42, 255), ("norme", 271, 378), ("NMB-003", 393, 545),
                          ("du", 559, 599), ("Canada.", 614, 751))),
    (ARIAL, 11, 518, 549, (("Covered", 42, 184), ("by", 199, 237), ("one", 251, 313), ("or", 327, 360),
                          ("more", 374, 459), ("of", 473, 504), ("U.S.", 518, 584), ("Patent", 600, 707),
                          ("Nos.", 722, 796))),
    (ARIAL, 11, 567, 597, (("5,551,693,", 42, 220), ("5,716,274,", 239, 412), ("and", 429, 491),
                          ("6,231,444.", 512, 689))),
    (ARIAL, 6, 619, 656, (("Sony", 42, 182), ("Computer", 197, 485), ("Entertainment", 500, 911),
                          ("Inc.", 930, 1020), ("D", 1182, 1208))),
    (ARIAL_BOLD, 8, 402.5, 440, (("LISTED", 1010, 1143),)),
    (ARIAL, 12, 448, 481, (("ACCESSORY", 964, 1189),)),
    (ARIAL, 9, 490.5, 519.5, (("I.T.E.13C1", 990, 1163),)),
    (ARIAL, 13, 554, 592.5, (("MADE", 885, 1006), ("IN", 1022, 1059), ("CHINA", 1075, 1207))),
)

# ----------------------------------------------------------------------
#  Meshes
# ----------------------------------------------------------------------

def load(folder, name):
    """A mesh as triangle corners: positions, normals and places in the
    picture."""
    v, vt, vn, at = [], [], [], []
    with open(os.path.join(folder, name), encoding="utf-8") as fh:
        for line in fh:
            head, *rest = line.split() or [""]
            if head == "v":
                v.append([float(x) for x in rest])
            elif head == "vt":
                vt.append([float(x) for x in rest])
            elif head == "vn":
                vn.append([float(x) for x in rest])
            elif head == "f":
                c = [[int(k) - 1 for k in tok.split("/")] for tok in rest]
                at += [(c[0], c[i], c[i + 1]) for i in range(1, len(c) - 1)]
    at = np.array(at)
    return np.array(v)[at[..., 0]], np.array(vn)[at[..., 2]], np.array(vt)[at[..., 1]]


def save(name, p, n, t):
    """Write triangle corners. What occurs twice is written once."""
    def listed(rows, digits):
        seen = {}
        rows = np.round(rows.reshape(-1, rows.shape[-1]), digits) + 0.0
        at = [seen.setdefault(r, len(seen) + 1) for r in map(tuple, rows.tolist())]
        return list(seen), np.array(at).reshape(-1, 3)

    n = n / np.maximum(np.linalg.norm(n, axis=-1, keepdims=True), 1e-12)
    (v, a), (vt, b), (vn, c) = listed(p, 4), listed(t, 4), listed(n, 3)
    stem = os.path.splitext(name)[0]
    count = 0
    with open(os.path.join(OUT, name), "w", encoding="utf-8", newline="\n") as fh:
        fh.write(f"# {stem}\n" + "".join(f"# {h}\n" for h in CREDIT) + f"o {stem}\n")
        fh.writelines("v %.4f %.4f %.4f\n" % q for q in v)
        fh.writelines("vt %.4f %.4f\n" % q for q in vt)
        fh.writelines("vn %.3f %.3f %.3f\n" % q for q in vn)
        for i, j, k in zip(a, b, c):
            if len(set(i.tolist())) == 3:
                fh.write("f " + " ".join("%d/%d/%d" % q for q in zip(i, j, k)) + "\n")
                count += 1
    return count


def height(p, x, z):
    """How far to the front some triangles reach at a place. The front is
    where y is smallest."""
    a, b, c = p[:, 0], p[:, 1], p[:, 2]
    d = (b[:, 2] - c[:, 2]) * (a[:, 0] - c[:, 0]) + (c[:, 0] - b[:, 0]) * (a[:, 2] - c[:, 2])
    d = np.where(np.abs(d) < 1e-9, 1e-9, d)
    u = ((b[:, 2] - c[:, 2]) * (x - c[:, 0]) + (c[:, 0] - b[:, 0]) * (z - c[:, 2])) / d
    w = ((c[:, 2] - a[:, 2]) * (x - c[:, 0]) + (a[:, 0] - c[:, 0]) * (z - c[:, 2])) / d
    on = (u > -1e-6) & (w > -1e-6) & (u + w < 1 + 1e-6)
    return (u * a[:, 1] + w * b[:, 1] + (1 - u - w) * c[:, 1])[on].min()


# ----------------------------------------------------------------------
#  Round outlines
# ----------------------------------------------------------------------

def in_fields(q):
    """The points on the fields around the keys, which are flat."""
    on = np.zeros(q.shape[:-1], bool)
    for arms in FIELDS:
        for x0, z0, x1, z1 in arms:
            on |= ((q[..., 0] > x0 - 0.7) & (q[..., 0] < x1 + 0.7)
                   & (q[..., 2] > z0 - 0.7) & (q[..., 2] < z1 + 0.7))
    return on & (q[..., 1] < -19.0)


def bends(p, n, still):
    """How far the middle of each side has to move to lie on the curve that
    the normals at its two ends describe. A side that only one triangle has
    stays straight, and so does one that runs around a sharp corner or lies
    in a place that has to stay `still`."""
    a, b, m, k = p, np.roll(p, -1, 1), n, np.roll(n, -1, 1)
    d = b - a
    most = 0.5 * np.linalg.norm(d, axis=2)
    s, e = (d * m).sum(2), -(d * k).sum(2)
    s, e = np.where(np.abs(s) > most, 0, s), np.where(np.abs(e) > most, 0, e)
    step = -(s[..., None] * m + e[..., None] * k) / 8
    step[still(a) & still(b)] = 0

    spot = np.unique(p.reshape(-1, 3).round(4), axis=0, return_inverse=True)[1].reshape(-1, 3)
    side = np.sort(np.stack([spot, np.roll(spot, -1, 1)], -1), -1).reshape(-1, 2)
    _, key, count = np.unique(side, axis=0, return_inverse=True, return_counts=True)
    key = key.reshape(-1)
    order = np.lexsort((np.linalg.norm(step, axis=2).reshape(-1), key))
    largest = order[np.r_[key[order][1:] != key[order][:-1], True]]
    step = step.reshape(-1, 3)[largest][key]
    step[count[key] != 2] = 0
    return step.reshape(-1, 3, 3)


def divided(c, step, cut):
    """Triangles of corner values with some of their sides cut in the
    middle."""
    m = (c + np.roll(c, -1, 1)) / 2
    m[..., :3] += step
    m[..., 3:6] /= np.maximum(np.linalg.norm(m[..., 3:6], axis=2, keepdims=True), 1e-12)
    many = cut.sum(1)
    out = [c[many == 0]]
    for i in range(3):
        j, k = (i + 1) % 3, (i + 2) % 3
        on = (many == 1) & cut[:, i]
        a, b, e, q = c[on, i], c[on, j], c[on, k], m[on, i]
        out += [np.stack([a, q, e], 1), np.stack([q, b, e], 1)]
        on = (many == 2) & ~cut[:, i]
        a, b, e, q, r = c[on, i], c[on, j], c[on, k], m[on, j], m[on, k]
        near = (np.linalg.norm(a[:, :3] - q[:, :3], axis=1)
                <= np.linalg.norm(b[:, :3] - r[:, :3], axis=1))[:, None, None]
        out += [np.stack([r, q, e], 1),
                np.where(near, np.stack([a, b, q], 1), np.stack([a, b, r], 1)),
                np.where(near, np.stack([a, q, r], 1), np.stack([b, q, r], 1))]
    c, m = c[many == 3], m[many == 3]
    out += [np.stack([c[:, i], m[:, i], m[:, (i + 2) % 3]], 1) for i in range(3)] + [m]
    return np.concatenate(out)


def rounded(parts, room):
    """The parts with a finer curve where they bend most, with no more than
    `room` triangles added in all. A round button and a stick's cap stand out
    against what lies behind them, so theirs is finer yet."""
    fine = {**dict.fromkeys(SYMBOLS, 0.7), "Special": 0.6, **dict.fromkeys(CAPS, 0.5)}


    def finer(least):
        out = {}
        for name, corners in parts.items():
            c = np.concatenate(corners, 2)
            still = in_fields if name == "MainBody" else lambda q: np.zeros(q.shape[:-1], bool)
            for _ in range(4):
                step = bends(c[..., :3], c[..., 3:6], still)
                cut = np.linalg.norm(step, axis=2) > least * fine.get(name, 1)
                if not cut.any():
                    break
                c = divided(c, step, cut)
            out[name] = c[..., :3], c[..., 3:6], c[..., 6:]
        return out

    before = sum(len(c[0]) for c in parts.values())
    low, high = 0.004, 1.0
    for _ in range(16):
        least = (low * high) ** 0.5
        if sum(len(c[0]) for c in finer(least).values()) - before > room:
            low = least
        else:
            high = least
    print(f"  sides that bend by {high:.3f} mm and more are cut")
    return finer(high)


# ----------------------------------------------------------------------
#  Keys
# ----------------------------------------------------------------------

def outline(corners, radii, steps=4):
    """A polygon with round corners: points on it and the way out at each.
    The corners run counterclockwise."""
    c = np.array(corners, float)
    points, ways = [], []
    for i, r in enumerate(radii):
        back, on = ((c[j] - c[i]) / np.linalg.norm(c[j] - c[i]) for j in (i - 1, (i + 1) % len(c)))
        half = np.arccos(np.dot(back, on)) / 2
        middle = c[i] + (back + on) / np.linalg.norm(back + on) * r / np.sin(half)
        first, last = np.arctan2(back[0], -back[1]), np.arctan2(-on[0], on[1])
        turn = first + (last - first) % (2 * np.pi) * np.linspace(0, 1, steps + 1)
        way = np.column_stack([np.cos(turn), np.sin(turn)])
        points.append(middle + r * way)
        ways.append(way)
    return np.concatenate(points), np.concatenate(ways)


def cross_key(name):
    """The hole of a directional key: points on its edge, the way out at
    each, and the direction the key points in."""
    h, turn = HOLE, np.radians(TURNS[name])
    p, w = outline(((-h["half"], h["wall"]), (0, h["tip"]), (h["half"], h["wall"]),
                    (h["half"], h["far"]), (-h["half"], h["far"])),
                   (h["corner"], h["point"], h["corner"], h["corner"], h["corner"]))
    spin = np.array([[np.cos(turn), np.sin(turn)], [-np.sin(turn), np.cos(turn)]])
    return p @ spin + CROSS, w @ spin, np.array([0.0, 1.0]) @ spin


def key(edge, way, ground, taper, soft, high, sink=None):
    """A key over the edge of its foot: walls that lean in, a round edge and
    a flat top. `sink` is the direction the key points in: its top sinks
    toward the middle of the cross."""
    upright = np.arctan2(taper, high - soft)
    rings = [(0.0, -0.4, upright), (taper, high - soft, upright)]
    rings += [(taper + soft * (1 - np.cos(a)), high - soft + soft * np.sin(a), max(a, upright))
              for a in np.radians((35, 65, 90))]
    top = np.array([0.0, -1.0, 0.0])
    slope = 0.0
    if sink is not None:
        slope = KEY["lean"]
        top = np.array([-slope * sink[0], -1.0, -slope * sink[1]])
        top /= np.linalg.norm(top)

    def lowered(q, up):
        if sink is None:
            return np.zeros(len(q))
        off = np.maximum(HOLE["far"] - 1.4 - (q - CROSS) @ sink, 0)
        return np.clip(up / high, 0, 1) * slope * off

    points, normals = [], []
    for inset, up, tilt in rings:
        q = edge - way * inset
        points.append(np.column_stack([q[:, 0], ground - up + lowered(q, up), q[:, 1]]))
        normals.append(np.column_stack([way[:, 0], np.zeros(len(q)), way[:, 1]]) * np.cos(tilt)
                       + top * np.sin(tilt))
    m = len(edge)
    middle = points[-1].mean(0)
    q = np.array([middle[[0, 2]]])
    middle[1] = (ground - high + lowered(q, high))[0]
    points.append(np.repeat(middle[None], m, 0))
    normals.append(np.repeat(top[None], m, 0))

    v, n = np.concatenate(points), np.concatenate(normals)
    i, j = np.arange(m), (np.arange(m) + 1) % m
    at = []
    for r in range(len(points) - 1):
        at.append(np.column_stack([i + r * m, j + r * m, i + (r + 1) * m]))
        if r < len(points) - 2:
            at.append(np.column_stack([j + r * m, j + (r + 1) * m, i + (r + 1) * m]))
    at = np.concatenate(at)
    over = np.einsum("ij,ij->i", np.cross(v[at[:, 1]] - v[at[:, 0]], v[at[:, 2]] - v[at[:, 0]]),
                     n[at].mean(1)) < 0
    at[over] = at[over][:, ::-1]
    return v[at], n[at]


# ----------------------------------------------------------------------
#  Signs
# ----------------------------------------------------------------------

def curve(*points):
    """A line through cubic curves: a start, then two handles and an end for
    each curve."""
    q = np.array(points, float)
    t = np.linspace(0, 1, 7)[:, None]
    out = [q[:1]]
    for i in range(0, len(q) - 1, 3):
        a, b, c, d = q[i:i + 4]
        out.append(((1 - t) ** 3 * a + 3 * (1 - t) ** 2 * t * b + 3 * (1 - t) * t * t * c + t ** 3 * d)[1:])
    return np.concatenate(out)


def letter(which, w):
    """A capital one high and w wide, drawn with a line of one weight the way
    the real words are."""
    t = STROKE
    b, h = 0.92 * t, t / 2
    up, low = 1.015 - h, h - 0.015
    if which == "S":
        path = curve((0.97 * w - h, 0.69), (0.97 * w - h, 0.86), (0.68 * w, up), (0.49 * w, up),
                     (0.27 * w, up), (h + 0.035 * w, 0.87), (h + 0.035 * w, 0.735),
                     (h + 0.035 * w, 0.60), (0.25 * w, 0.565), (0.50 * w, 0.515),
                     (0.78 * w, 0.46), (w - h, 0.42), (w - h, 0.275),
                     (w - h, 0.13), (0.74 * w, low), (0.51 * w, low),
                     (0.27 * w, low), (h, 0.14), (h, 0.325))
        return LineString(path).buffer(h, cap_style="flat")
    if which == "C":
        path = curve((w - 1.1 * h, 0.665), (0.93 * w, 0.86), (0.76 * w, up), (0.54 * w, up),
                     (0.25 * w, up), (h, 0.80), (h, 0.5), (h, 0.20), (0.25 * w, low), (0.54 * w, low),
                     (0.78 * w, low), (0.95 * w, 0.17), (w - h, 0.365))
        return LineString(path).buffer(h, cap_style="flat")
    if which == "T":
        return box(0, 1 - b, w, 1).union(box(w / 2 - h, 0, w / 2 + h, 1))
    if which == "A":
        leg = Polygon([(0, 0), (1.08 * t, 0), (w / 2 + 0.54 * t, 1), (w / 2 - 0.54 * t, 1)])
        return unary_union([leg, scale(leg, -1, 1, origin=(w / 2, 0)), box(0.22 * w, 0.27, 0.78 * w, 0.27 + b)])
    stem = box(0, 0, t, 1)
    if which == "L":
        return stem.union(box(0, 0, w, b))
    if which == "E":
        return unary_union([stem, box(0, 1 - b, 0.98 * w, 1), box(0, 0.47, 0.92 * w, 0.47 + b), box(0, 0, w, b)])
    if which == "R":
        side = 0.93 * w - h
        bowl = np.concatenate([[(h, 1 - b / 2)], curve((0.58 * w, 1 - b / 2), (0.82 * w, 1 - b / 2),
                               (side, 0.90), (side, 0.735), (side, 0.56), (0.80 * w, 0.475), (0.58 * w, 0.475)),
                               [(h, 0.475)]])
        leg = curve((0.56 * w, 0.475), (0.80 * w, 0.475), (0.84 * w, 0.40), (0.86 * w, 0.24),
                    (0.87 * w, 0.12), (0.875 * w, 0.06), (0.93 * w, -0.04))
        drawn = unary_union([LineString(bowl).buffer(h, cap_style="flat"), LineString(leg).buffer(h, cap_style="flat")])
        return stem.union(drawn).intersection(box(0, 0, w, 1.02))
    raise SystemExit(f"no letter {which}")


def words():
    """SELECT and START over their keys."""
    out = []
    for text, (x0, x1, z1, z0), places in WORDS:
        for which, (a, b) in zip(text, places):
            a, b = x0 + (x1 - x0) * a, x0 + (x1 - x0) * b
            g = letter(which, (b - a) / (z1 - z0))
            out.append(translate(scale(g, z1 - z0, z1 - z0, origin=(0, 0)), a, z0))
    return unary_union(out).simplify(0.004)


def polygons(rings):
    """Outlines as a shape: each one an edge and its holes."""
    return unary_union([Polygon(edge, holes) for edge, *holes in rings])


def symbol(kind, x, z):
    """The line of a symbol around the middle of its button."""
    if kind == "circle":
        return Point(x, z).buffer(3.68, quad_segs=14).difference(Point(x, z).buffer(3.08, quad_segs=14))
    if kind == "square":
        q = box(x - 3.12, z - 3.12, x + 3.12, z + 3.12)
        return q.difference(q.buffer(-0.56, join_style="mitre"))
    if kind == "triangle":
        q = Polygon([(x - 3.74, z - 2.17), (x + 3.74, z - 2.17), (x, z + 4.27)])
        return q.difference(q.buffer(-0.60, join_style="mitre", mitre_limit=10))
    return unary_union([LineString([(x - 2.76, z - 2.76 * a), (x + 2.76, z + 2.76 * a)]).buffer(0.30, cap_style="flat")
                        for a in (1, -1)])


def lay(name, part, area, view=FRONT, place=None):
    """Write a sign that lies on a part. `place` gives it places in a picture
    of its own. What faces the viewer farther behind takes no print: from the
    back that is the undercut rim of the stick housings."""
    p, n = signs.printed(part, area, view, name, OUT)
    toward = p @ np.array(view["viewer"], float)
    p, n = p[toward.min(1) > toward.max() - 5], n[toward.min(1) > toward.max() - 5]
    if place is None:
        return signs.save(name, p, n, [name, *CREDIT, f"Lies on {part}"], OUT)
    return save(name, p, n, place(p))


# ----------------------------------------------------------------------
#  The picture
# ----------------------------------------------------------------------

def placed(p, t):
    """Where the front of a part lies in the picture: points for a
    millimeter, and the place of x = 0, z = 0."""
    f = np.cross(p[:, 1] - p[:, 0], p[:, 2] - p[:, 0])
    on = f[:, 1] < -0.9 * np.linalg.norm(f, axis=1)
    p, t = p[on], t[on]
    x, z = p[..., 0].ravel(), p[..., 2].ravel()
    u, v = t[..., 0].ravel() * ATLAS, (1 - t[..., 1].ravel()) * ATLAS
    one, none = np.ones(len(x)), np.zeros(len(x))
    a = np.stack([np.column_stack([x, one, none]), np.column_stack([-z, none, one])], 1)
    uv = np.column_stack([u, v])
    on = np.ones(len(x), bool)
    for _ in range(12):
        fit = np.linalg.lstsq(a[on].reshape(-1, 3), uv[on].reshape(-1), rcond=None)[0]
        off = np.abs(a @ fit - uv).max(1)
        on = off <= max(0.5, 2 * np.median(off))
    if off[on].max() > 0.5 or on.mean() < 0.8:
        raise SystemExit("a part does not lie flat in the picture")
    return fit


def on_sheet(p, place):
    """The places in the picture of points seen from the front."""
    s, x0, y0 = place
    return np.stack([(x0 + s * p[..., 0]) / ATLAS, 1 - (y0 - s * p[..., 2]) / ATLAS], -1)


def blurred(a, wide):
    """A field of numbers, blurred."""
    r = int(np.ceil(3 * wide))
    k = np.exp(-0.5 * (np.arange(-r, r + 1) / wide) ** 2)
    k /= k.sum()
    for axis in (0, 1):
        a = np.apply_along_axis(lambda q: np.convolve(np.pad(q, r, mode="wrap"), k, mode="valid"), axis, a)
    return a


class Picture:
    """The model's picture while it is painted."""

    def __init__(self, path):
        self.a = np.asarray(Image.open(path).convert("RGB"), dtype=float).copy()
        self.luck = np.random.RandomState(3)

    def cover(self, shape, place):
        """Which points a shape touches and how much of each it covers."""
        s, x0, y0 = place
        fine = 8
        q = shapely.transform(shape, lambda c: np.column_stack([x0 + s * c[:, 0], y0 - s * c[:, 1]]))
        a, b, c, d = q.bounds
        a, b = max(int(a) - 3, 0), max(int(b) - 3, 0)
        c, d = min(int(c) + 4, ATLAS), min(int(d) + 4, ATLAS)
        im = Image.new("L", ((c - a) * fine, (d - b) * fine), 0)
        draw = ImageDraw.Draw(im)
        for g in getattr(q, "geoms", [q]):
            for ring, ink in ((g.exterior, 255), *((r, 0) for r in g.interiors)):
                draw.polygon([((x - a) * fine - 0.5, (y - b) * fine - 0.5) for x, y in ring.coords], fill=ink)
        m = np.asarray(im, dtype=float).reshape(d - b, fine, c - a, fine).mean((1, 3)) / 255
        return (slice(b, d), slice(a, c)), m[..., None]

    def paint(self, shape, place, tone, grain=0.0, wide=0.6):
        """One tone over a shape, with a grain if it has one."""
        at, m = self.cover(shape, place)
        ink = np.full(m.shape, float(tone))
        if grain:
            ink += self.noise(m.shape[:2], wide)[..., None] * grain
        self.a[at] = self.a[at] * (1 - m) + ink * m

    def noise(self, size, wide):
        a = blurred(self.luck.standard_normal(size), wide)
        return a / a.std()

    def heal(self, shape, place, grain=0.0):
        """Take a sign out: what surrounds it closes over it."""
        at, m = self.cover(shape, place)
        m = m[..., 0] > 0
        a = self.a[at].copy()
        a[m] = np.median(a[~m], axis=0)
        for _ in range(1500):
            a[m] = ((np.roll(a, 1, 0) + np.roll(a, -1, 0) + np.roll(a, 1, 1) + np.roll(a, -1, 1)) / 4)[m]
        if grain:
            a[m] += (self.noise(m.shape, 0.6)[..., None] * grain)[m]
        self.a[at] = a

    def rubber(self, x, z, place, deep):
        """The coarse grain of a stick's cap around its middle, lit from
        above. It fades before the steep rim, which is smooth."""
        s, x0, y0 = place
        at, m = self.cover(Point(x, z).buffer(9.9), place)
        rows, columns = np.mgrid[at]
        far = np.hypot((columns + 0.5 - x0) / s - x, (y0 - rows - 0.5) / s - z)
        h = blurred(self.luck.standard_normal(far.shape), 1.1)
        h -= blurred(h, 2.4)
        lit = np.roll(h, -1, 0) - np.roll(h, 1, 0)
        self.a[at] *= 1 + (deep * lit / lit.std() * np.clip(9.2 - far, 0, 1))[..., None] * m

    def calm(self, p, t):
        """Even out the front wall of a part along its strip in the picture.
        The strip is seven points high, so that every point of it would show
        as a stripe on the wall."""
        f = np.cross(p[:, 1] - p[:, 0], p[:, 2] - p[:, 0])
        q = t[f[:, 1] < -0.6 * np.linalg.norm(f, axis=1)].reshape(-1, 2) * ATLAS
        (a, b), (c, d) = q.min(0), q.max(0)
        at = slice(int(ATLAS - d) - 1, int(ATLAS - b) + 2), slice(int(a) - 2, int(c) + 3)
        strip = self.a[at]
        wide = np.pad(strip, ((0, 0), (40, 40), (0, 0)), mode="edge")
        self.a[at] = np.stack([wide[:, i:i + 81].mean(1) for i in range(strip.shape[1])], 1)

    def save(self, path):
        Image.fromarray(np.clip(self.a + 0.5, 0, 255).astype(np.uint8), "RGB").save(
            path, "JPEG", quality=92, subsampling=0, optimize=True)


def label():
    """The label as a picture: black, with its print left open in silver."""
    k = 4 * LABEL_WIDTH / SHEET[0]
    size = LABEL_WIDTH * 4, round(LABEL_WIDTH * SHEET[1] / SHEET[0]) * 4
    ink = Image.new("L", size, 0)
    draw = ImageDraw.Draw(ink)

    def at(*xy):
        return [(x * k, y * k) for x, y in xy]

    def fill(shape, tone=255):
        for g in getattr(shape, "geoms", [shape]):
            draw.polygon(at(*g.exterior.coords), fill=tone)
            for r in g.interiors:
                draw.polygon(at(*r.coords), fill=0)

    def ring(x, y, r, thick):
        return Point(x, y).buffer(r, quad_segs=48).difference(Point(x, y).buffer(r - thick, quad_segs=48))

    def word(font, more, top, foot, text, x0, x1):
        f = ImageFont.truetype(os.path.join(r"C:\Windows\Fonts", font), 400)
        capital = f.getbbox("H")
        big = Image.new("L", (int(f.getlength(text)) + 200, 640), 0)
        ImageDraw.Draw(big).text((100, 60), text, font=f, fill=255, stroke_width=more)
        left, _, right, _ = big.getbbox()
        kx, ky = (x1 - x0) * k / (right - left), (foot - top) * k / (capital[3] - capital[1])
        big = big.crop((left, 0, right, 640)).resize((round((x1 - x0) * k), round(640 * ky)), Image.LANCZOS)
        spot = round(x0 * k), round(top * k - (60 + capital[1]) * ky)
        ink.paste(Image.composite(big, ink.crop((*spot, spot[0] + big.width, spot[1] + big.height)), big), spot)

    for font, more, top, foot, row in PRINT:
        for text, x0, x1 in row:
            word(font, more, top, foot, text, x0, x1)

    # SONY and the ring around its R, and the rule below them.
    maker = polygons(SONY)
    x0, z0, x1, z1 = maker.bounds
    fill(shapely.transform(maker, lambda c: np.column_stack([
        41 + (c[:, 0] - x0) / (x1 - x0) * 386, 35 + (z1 - c[:, 1]) / (z1 - z0) * 66])))
    fill(ring(469, 64.5, 36.5, 3.6))
    word(ARIAL, 0, 44, 83, "R", 454, 485)
    fill(box(41, 116, 1207, 127))

    # Direct current: a line over three dashes.
    fill(box(756, 286.5, 800, 290.5))
    for x in (756, 773, 790):
        fill(box(x, 299, x + 11, 303))

    # The FCC mark: an F, and a C inside a C.
    fill(unary_union([
        box(775, 348.5, 800, 460.5), box(775, 328.5, 845, 353).difference(box(775, 328.5, 795, 348.5)),
        Point(795, 348.5).buffer(20, quad_segs=16).intersection(box(775, 328.5, 795, 348.5)),
        box(795, 328.5, 845, 353), box(795, 387.5, 845, 405.5)]))
    mouth = lambda up, low: box(899.5, up, 980, low)
    fill(ring(899.5, 397, 63.7, 19.4).difference(mouth(369.7, 424.7)))
    fill(ring(899.5, 397, 40.0, 19.0).difference(mouth(384.7, 410)))

    # The UL mark: U and L in a ring, C to its left and US to its right.
    fill(ring(1077.5, 320.5, 73.5, 18.6))
    fill(unary_union([box(1041.3, 280.7, 1053.8, 322), box(1067.2, 280.7, 1079.7, 322),
                      ring(1060.5, 321.5, 19.2, 12.5).intersection(box(1041, 321.5, 1080, 342)),
                      box(1084, 301.3, 1096.5, 360.7), box(1084, 348.2, 1115.3, 360.7)]))
    word(ARIAL_BOLD, 6, 320.5, 361, "C", 971, 998)
    word(ARIAL_BOLD, 6, 320.5, 361, "US", 1159, 1209)

    paper = Image.new("L", size, BLACK)
    paper.paste(Image.new("L", size, SILVER), (0, 0), ink)
    ImageDraw.Draw(paper).rectangle([*at((40, 683))[0], *at((1208, 827))[0]], fill=STRIP)
    small = paper.resize((size[0] // 4, size[1] // 4), Image.BOX)
    tones = np.round(np.linspace(BLACK, STRIP, 8)).astype(int)
    index = np.abs(np.asarray(small, dtype=int)[..., None] - tones).argmin(-1).astype(np.uint8)
    out = Image.fromarray(index, "P")
    out.putpalette([c for tone in tones for c in (int(tone),) * 3])
    return out


# ----------------------------------------------------------------------

def main():
    if len(sys.argv) != 2:
        raise SystemExit(__doc__)
    former = sys.argv[1]
    parts = {n[:-4]: load(former, n) for n in sorted(os.listdir(former)) if n.endswith(".obj")}
    before = sum(len(c[0]) for c in parts.values())
    shell = parts["MainBody"]
    toward = np.cross(shell[0][:, 1] - shell[0][:, 0], shell[0][:, 2] - shell[0][:, 0])
    face = shell[0][toward[:, 1] < -0.5 * np.linalg.norm(toward, axis=1)]

    # Keys. Each keeps its place in the picture.
    holes, feet, made = {}, {}, {}
    for name in TURNS:
        edge, way, points = cross_key(name)
        holes[name] = Polygon(edge)
        foot = edge - way * KEY["gap"]
        feet[name] = foot, way, KEY["taper"], KEY["soft"]
        made[name] = key(foot, way, height(face, *CROSS), KEY["taper"], KEY["soft"], KEY["high"], points)
    for name, (hole, hole_corner, corners, corner) in SMALL.items():
        holes[name] = Polygon(outline(hole, (hole_corner,) * len(hole))[0])
        foot, way = outline(corners, (corner,) * len(corners), 3)
        foot = foot + way * SMALL_KEY["out"]
        x0, z0, x1, z1 = holes[name].bounds
        x, z = foot.mean(0)
        ground = max(height(face, *q) for q in ((x0 - 0.3, z), (x1 + 0.3, z), (x, z0 - 0.3), (x, z1 + 0.3)))
        feet[name] = foot, way, SMALL_KEY["taper"], SMALL_KEY["soft"]
        made[name] = key(foot, way, ground, SMALL_KEY["taper"], SMALL_KEY["soft"], SMALL_KEY["high"])
    places = {n: placed(parts[n][0], parts[n][2]) for n in (*made, *CIRCLES)}
    total = 0
    for name, (p, n) in made.items():
        total += save(name + ".obj", p, n, on_sheet(p, places[name]))
    print(f"  keys {total:,} triangles")

    # Round outlines on every other part.
    for name, corners in rounded({n: c for n, c in parts.items() if n not in made}, ROOM).items():
        total += save(name + ".obj", *corners)

    # Signs.
    middle = {n: (parts[n][0].min((0, 1)) + parts[n][0].max((0, 1)))[[0, 2]] / 2 for n in (*SYMBOLS, "Special")}
    maker, text = polygons(SONY), words()
    x, z, wide = PS_PLACE
    player = translate(scale(polygons(PS_SIGN), wide, wide, origin=(0, 0)), x, z)
    count = lay("SonyLogo.obj", "MainBody.obj", maker)
    count += lay("Words.obj", "MainBody.obj", text)
    count += lay("SpecialIcon.obj", "Special.obj", player)
    drawn = {n: symbol(kind, *middle[n]) for n, kind in SYMBOLS.items()}
    for name, shape in drawn.items():
        count += lay(name + "-Symbol.obj", name + ".obj", shape)
    right, left, top, foot = LABEL
    area = box(-left, foot, -right, top).buffer(-LABEL_CORNER).buffer(LABEL_CORNER, quad_segs=4)
    count += lay("Label.obj", "MainBody.obj", area, signs.BEHIND, lambda p: np.stack(
        [(left - p[..., 0]) / (left - right), 1 - (top - p[..., 2]) / (top - foot)], -1))
    label().save(os.path.join(OUT, "Label.png"), bits=4, optimize=True)
    total += count
    print(f"  signs {count:,} triangles")
    print(f"  {before:,} triangles before, {total:,} now")

    # The picture.
    art = Picture(os.path.join(former, "Body.jpg"))
    front = placed(shell[0], shell[2])
    for shape in (maker, text):
        x0, z0, x1, z1 = shape.bounds
        for g in ([shape] if shape is maker else [shape.intersection(box(-30, z0, 0, z1)), shape.intersection(box(0, z0, 30, z1))]):
            x0, z0, x1, z1 = g.bounds
            art.heal(box(x0 - 0.45, z0 - 0.4, x1 + 0.45, z1 + 0.4), front, grain=1.1)
    art.heal(player.buffer(0.4), front)
    lower = lambda g: translate(g, 0, -0.13)
    for arms in FIELDS:
        cross = unary_union([box(*a) for a in arms]).buffer(-0.35, join_style="mitre")
        art.paint(cross.buffer(-0.8).buffer(0.8, quad_segs=6), front, FIELD)
    line = [Polygon(t).buffer(0.17, join_style="mitre").buffer(-0.2).buffer(0.2) for t in ENGRAVED]
    line = unary_union([q.buffer(GROOVE / 2).difference(q.buffer(-GROOVE / 2)) for q in line])
    rims = {n: Point(middle[n]).buffer(np.ptp(parts[n][0][..., 0]) / 2 + 0.42, quad_segs=24) for n in SYMBOLS}
    gaps = unary_union([line, *(holes[n] for n in TURNS), *rims.values()])
    art.paint(lower(gaps), front, RIM)
    art.paint(gaps, front, GAP)
    for name in SMALL:
        art.paint(holes[name], front, GAP)
    for name, (foot, way, taper, soft) in feet.items():
        tone, grain = (KEY_TOP, 3.6) if name in TURNS else (SMALL_TOP, 0.0)
        art.paint(Polygon(foot).buffer(0.8 if name in TURNS else 0), places[name], WALL)
        art.paint(Polygon(foot - way * (taper + 0.2 * soft)), places[name], tone, grain)
    for name in SYMBOLS:
        art.paint(Point(middle[name]).buffer(6.6), places[name], ROUND)
    for name in CAPS:
        p = parts[name][0]
        art.rubber(*(p.min((0, 1)) + p.max((0, 1)))[[0, 2]] / 2, places[name], RUBBER)
    for name in ("L1", "R1"):
        art.calm(parts[name][0], parts[name][2])
    art.save(os.path.join(OUT, "Body.jpg"))
    for name in ("Body.jpg", "Label.png"):
        print(f"  {name} {os.path.getsize(os.path.join(OUT, name)):,} bytes")


if __name__ == "__main__":
    main()
