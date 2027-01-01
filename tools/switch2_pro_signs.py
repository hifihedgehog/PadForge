"""Put the printed and the sunken signs on the Switch 2 Pro Controller.

Usage:
    pip install numpy pillow shapely
    python tools/switch2_pro_signs.py FORMER

FORMER is a folder with the model's files as they were before this tool
(CButton.obj, the other meshes and Switch2Pro_Diffuse.jpg). The new files go
to PadForge.App/3DModels/Switch2Pro.

The mesh has no logo and an empty back, its letters and arrows are a few
texels wide in the picture, and its sunken signs were painted dark red. The
shapes, places and colors below were measured in Nintendo's own pictures of
the controller and in photos of it.

Print. The logo, the letters A, B, X and Y and the four arrows are meshes of
their own. Each is cut out of the part it is printed on: the part's triangles
are clipped to the outline and the pieces are raised 0.08 mm along the
surface normals, so the print follows the surface and is shaded like it. The
old letters and arrows are painted over in the picture. The sign of Nintendo
and the type line on the back are black like the logo and share its mesh. The
first Switch Pro Controller is drawn with this model too and has a mesh of its
own for them: the logo without the 2, and its own type number.

The C. The mesh has a thin C sunk into its button. It is leveled, and the
bold round one of the real button is sunk into the same place, 0.2 mm deep.

Colors. Every sunken sign has places of its own in the picture, and they get
their color there. The plate, the bumpers and the triggers of the top edge
were pure white and are light gray, and so are the domes below the sticks,
which had a grain. The port was light gray inside. It is black with a dark
gray tongue, and WellFill.obj, the strip behind the top edge, ends below its
floor now. Nothing in the picture moves.
"""
import os
import sys

import numpy as np
import shapely
from PIL import Image, ImageDraw, ImageFilter
from shapely.geometry import Point, Polygon

PROJ_ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
MODELS = os.path.join(PROJ_ROOT, "PadForge.App", "3DModels", "Switch2Pro")
ATLAS = "Switch2Pro_Diffuse.jpg"

LIFT = 0.08                 # how far print stands above its part, in mm
FINE = 0.006                # how far a flattened curve may stray, in mm

# Seen from the front: x to the right, z up, the reader at -y.
FRONT = dict(right=(1, 0, 0), up=(0, 0, 1), viewer=(0, -1, 0))
BEHIND = dict(right=(-1, 0, 0), up=(0, 0, 1), viewer=(0, 1, 0))


# ----------------------------------------------------------------------
#  Shapes
# ----------------------------------------------------------------------

def lines(text, unit=0.01, fine=FINE):
    """The lines of a path written as in an SVG file (M, L, H, V, C and Z,
    absolute), curves as short straight pieces."""
    out, ring, k, word = [], [], "", ""
    numbers = []

    def step():
        nonlocal ring, numbers
        if k in "MZ" and ring:
            out.append(ring)
            ring = []
        if k in "ML":
            ring += [tuple(numbers[i:i + 2]) for i in range(0, len(numbers), 2)]
        elif k == "H":
            ring += [(n, ring[-1][1]) for n in numbers]
        elif k == "V":
            ring += [(ring[-1][0], n) for n in numbers]
        elif k == "C":
            for i in range(0, len(numbers), 6):
                a, b, c, d = (np.array(p) for p in (ring[-1], *zip(numbers[i:i + 6:2], numbers[i + 1:i + 6:2])))
                bend = max(np.abs(a - 2 * b + c).max(), np.abs(b - 2 * c + d).max())
                n = max(1, int(np.ceil(np.sqrt(0.75 * bend / fine))))
                t = np.linspace(0, 1, n + 1)[1:, None]
                ring += [tuple(p) for p in (1 - t) ** 3 * a + 3 * (1 - t) ** 2 * t * b
                         + 3 * (1 - t) * t * t * c + t ** 3 * d]
        numbers = []

    for c in text + "Z":
        if c.isdigit() or c in "-.":
            word += c
            continue
        if word:
            numbers.append(float(word) * unit)
            word = ""
        if c.isalpha():
            if k:
                step()
            k = c
    step()
    return out


def path(text, unit=0.01):
    """Closed outlines as an area. An outline inside another one is a hole."""
    area = Polygon()
    for ring in lines(text, unit):
        area = area.symmetric_difference(Polygon(ring))
    return area


def slab(left, low, right, top, round_left, round_right):
    """A box with round corners, one radius on the left and one on the right."""
    corners = [Point(x, z).buffer(r, quad_segs=int(np.ceil(2.3 * np.sqrt(r / FINE) / 2)))
               for x, r in ((left + round_left, round_left), (right - round_right, round_right))
               for z in (low + r, top - r)]
    return shapely.union_all(corners).convex_hull.intersection(shapely.box(left, low, right, top))


def disc(x, z, r):
    return Point(x, z).buffer(r, quad_segs=int(np.ceil(2.3 * np.sqrt(r / FINE) / 2)))


def moved(area, x, z):
    return shapely.transform(area, lambda c: c + (x, z))


# The logo: the two halves of the console, the 2, NINTENDO and SWITCH.
N = "M0 0V153H31L106 52V153H137V0H106L31 102V0Z"
TWO = ("M597 3564H981V3348H217V3524L504 3770C556 3814 613 3856 661 3906C680 3926 698 3949 711 3974"
       "C730 4013 728 4060 707 4097C686 4134 646 4156 605 4163C487 4180 406 4094 324 4025L179 4182"
       "C242 4253 317 4318 405 4355C492 4391 591 4401 682 4377C895 4320 1026 4088 916 3885"
       "C857 3778 693 3645 597 3564Z")
S = ("M-663 2890L-683 2840C-722 2854 -763 2865 -805 2857C-815 2855 -826 2852 -834 2845C-839 2839 -842 2832 -840 2825"
     "C-830 2778 -645 2811 -640 2711C-639 2689 -644 2668 -658 2651C-682 2622 -726 2615 -762 2613"
     "C-812 2611 -859 2622 -904 2643L-878 2692C-835 2670 -784 2657 -735 2669C-722 2672 -706 2679 -700 2693"
     "C-671 2765 -921 2711 -901 2836C-896 2869 -867 2890 -837 2901C-780 2922 -719 2908 -663 2890Z")
C = ("M575 2850L528 2809C522 2817 517 2824 510 2831C431 2899 313 2798 375 2712C389 2693 411 2679 435 2676"
     "C465 2671 497 2682 518 2704L528 2719L575 2678C536 2629 486 2601 422 2613C379 2620 342 2645 319 2681"
     "C251 2788 335 2927 460 2916C491 2914 521 2902 544 2883C556 2873 565 2862 575 2850Z")
W = "M-607 2908H-544L-489 2700L-429 2908H-378L-317 2699L-261 2908H-199L-280 2621H-350L-403 2810L-456 2621H-526Z"


def halves(first):
    """The two halves of the console and the 2. The first Switch has larger
    halves in the middle, and no number beside them."""
    if first:
        left = slab(-6.03, 33.23, -0.12, 45.37, 3.09, 0.08).difference(
            slab(-5.00, 34.29, -1.16, 44.31, 2.06, 0.01)).union(disc(-2.97, 41.71, 1.155))
        return left, slab(0.95, 33.23, 6.13, 45.37, 0.08, 3.09).difference(disc(3.41, 38.70, 1.135))
    left = slab(-9.81, 33.48, -4.86, 43.74, 2.62, 0.08).difference(
        slab(-8.98, 34.31, -5.69, 42.91, 1.79, 0.01)).union(disc(-7.245, 40.665, 0.965))
    right = slab(-3.84, 33.48, 0.45, 43.74, 0.08, 2.62).difference(disc(-1.805, 38.095, 1.035))
    return left, right, path(TWO)


def logo(first=False):
    nintendo = [moved(path(N), x, 29.85) for x in (-8.92, -4.92, 2.38)] + [
        shapely.box(-6.41, 29.85, -6.07, 31.38),
        path("M-247 3138H-118V3106H-165V2985H-198V3106H-247Z"),
        path("M-7 3138H112V3110H24V3077H105V3049H24V3014H112V2985H-7Z"),
        slab(4.0, 29.85, 6.44, 31.38, 0.1, 0.765).intersection(shapely.box(5.03, 29, 7, 32)).difference(
            slab(4.0, 30.17, 6.12, 31.06, 0.1, 0.445).intersection(shapely.box(5.34, 29, 7, 32))),
        disc(8.24, 30.615, 0.81).difference(disc(8.24, 30.615, 0.475))]
    switch = [path(S), path(W), shapely.box(-1.28, 26.21, -0.64, 29.08), path("M6 2908H250V2847H160V2621H98V2847H6Z"),
              path(C), path("M640 2908H700V2794H834V2908H893V2621H834V2735H700V2621H640Z")]
    return shapely.union_all([*halves(first), *nintendo, *switch])


# The sign on the back, seen from behind: Nintendo in its oval. The numbers
# run from the middle of the oval, whose place on the back is OVAL.
OVAL = 19.5
NINTENDO = {
    "N": ("M-1302 187H-1187L-1022 -84V187H-907V-185H-1022L-1188 77V-185H-1302Z", 0),
    "i": ("M-841 59H-729V-188H-841ZM-841 185H-730V110H-841Z", 0),
    "n": ("M-664 57H-560L-548 39C-528 57 -500 69 -470 69C-395 69 -337 30 -337 -42V-188H-446V-30C-446 5 -468 22 -500 22"
          "C-532 22 -555 5 -555 -30V-188H-664Z", 0),
    "t": ("M-272 142H-163V95H-99V61H-163V-189H-272V61H-334V95H-272Z", 0),
    "e": ("M226 -67H5C3 -100 5 -142 25 -158C50 -178 88 -168 100 -140C106 -127 108 -118 112 -106H219"
          "C195 -165 130 -203 53 -203C-40 -203 -111 -145 -111 -66C-111 14 -40 72 53 72C146 72 218 20 226 -67Z"
          "M3 -31H107C107 20 90 45 55 45C20 45 3 18 3 -31Z", 0),
    "n again": ("n", 921),
    "d": ("M942 186H831V50C812 62 790 71 762 71C680 71 625 10 625 -60C625 -133 680 -192 762 -192C795 -192 820 -182 832 -172"
          "V-186H942ZM740 -62C740 10 755 32 787 32C820 32 834 12 834 -40V-85C834 -138 818 -157 787 -157C755 -157 740 -135 740 -62Z", 0),
    "o": ("M982 -60C982 20 1050 79 1146 79C1242 79 1310 20 1310 -60C1310 -140 1242 -198 1146 -198C1050 -198 982 -140 982 -60Z"
          "M1096 -60C1096 25 1108 52 1146 52C1182 52 1194 25 1194 -60C1194 -145 1182 -171 1146 -171C1108 -171 1096 -145 1096 -60Z", 0),
    "R": ("M1307 153H1335C1352 153 1360 146 1360 135C1360 126 1354 120 1345 118L1363 97H1350L1333 117H1318V97H1307Z"
          "M1318 144V126H1334C1344 126 1349 129 1349 135C1349 141 1344 144 1334 144Z", 0),
}


def oval():
    """The oval, the letters and the small registered sign."""
    ring = slab(-16.24, -3.93, 16.24, 3.93, 3.93, 3.93).difference(slab(-15.30, -3.02, 15.30, 3.02, 3.02, 3.02))
    letters = [moved(path(NINTENDO[text][0] if text in NINTENDO else text), x * 0.01, 0) for text, x in NINTENDO.values()]
    return moved(shapely.union_all([ring, *letters, disc(13.31, 1.25, 0.585).difference(disc(13.31, 1.25, 0.505))]), 0, OVAL)


# The type line on the back: strokes in hundredths of a millimeter, capitals
# 1.29 mm high, and the left edge of each word as seen from behind. It is
# the line of the maker's picture. What else a controller carries there, such
# as marks of approval and its number, differs from market to market.
STROKE = 0.14
STROKES = {
    "B": (51, "M7 7V122H26C48 122 48 68 26 68H7M26 68C52 68 52 7 26 7H7"), "E": (46, "M46 122H7V7H46M7 67H42"),
    "\u00c9": (46, "M46 122H7V7H46M7 67H42M20 138L34 150"), "-": (39, "M2 52H37"),
    "0": (54, "M27 122C0 122 0 7 27 7C54 7 54 122 27 122"),
    "8": (53, "M26 70C3 70 3 122 26 122C49 122 49 70 26 70C-1 70 -1 7 26 7C53 7 53 70 26 70"),
    "I": (14, "M7 0V129"), "N": (58, "M7 0V129M10 125L48 4M51 0V129"), "P": (51, "M7 0V122H26C50 122 50 58 26 58H7"),
    "U": (55, "M7 129V34C7 -2 48 -2 48 34V129"), "T": (62, "M0 122H62M31 122V0"), "/": (42, "M3 0L39 129"),
    "R": (52, "M7 0V122H26C49 122 49 64 26 64H7M26 64L46 0"), "A": (66, "M4 0L33 126L62 0M13 40H53"),
    "D": (58, "M7 7V122H20C61 122 61 7 20 7H7"), ":": (14, "M7 0V16M7 70V86"),
    "5": (48, "M43 122H12L9 70C24 84 44 76 44 42C44 6 14 2 5 12"), "V": (60, "M4 129L30 4L56 129"),
    "=": (76, "M0 77H76M0 37H20M28 37H48M56 37H76"), "F": (44, "M44 122H7V0M7 67H40"),
    "C": (53, "M51 113C34 130 7 118 7 64C7 10 34 -1 51 16"), "K": (57, "M7 0V129M53 129L12 68L55 0"),
    "H": (58, "M7 0V129M51 0V129M7 67H51"), "1": (36, "M4 98L27 121V0"),
    "3": (49, "M8 114C22 127 42 121 42 97C42 78 30 68 15 68C33 68 44 56 44 36C44 4 15 1 5 15"),
}
TYPE_LINE = (("BEE-008", -15.68), ("INPUT", -11.03), ("/", -7.74), ("ENTR\u00c9E", -6.91), ("/", -2.94), ("ENTRADA", -2.18),
             (":", 2.95), ("5", 3.43), ("V", 4.24), ("=", 4.98), ("FCC", 6.53), ("ID:", 8.60), ("BKEBEE008", 10.22))
FIRST_LINE = (("HAC-013", -15.49),)
TYPE_LOW, TYPE_GAP = -4.25, 0.12


def type_line(words=TYPE_LINE):
    out = []
    for word, x in words:
        for c in word:
            wide, strokes = STROKES[c]
            out += [shapely.LineString(np.array(k) + (x, TYPE_LOW)).buffer(STROKE / 2, cap_style="flat", join_style="mitre")
                    for k in lines(strokes, fine=0.02)]
            x += wide * 0.01 + TYPE_GAP
    return shapely.union_all(out)


# The letters on the four buttons, in thousandths of a millimeter around the
# middle of each, and where that middle lies on the front. The strokes are
# 0.045 mm thinner on each side than the outlines here.
THINNER = 0.045
LETTERS = {
    "A": "M-1771 -1925H-1268L-807 -766H802L1262 -1925H1771L203 1925H-202Z"
         "M4 1326C-171 847 -335 412 -496 21L-640 -342H635L491 21C334 419 173 854 8 1326Z",
    "B": "M561 67C680 49 787 17 882 -29C977 -75 1059 -134 1127 -206C1195 -278 1247 -363 1283 -462"
         "C1320 -561 1338 -673 1338 -800C1338 -890 1325 -984 1298 -1083C1271 -1182 1226 -1279 1163 -1372"
         "C1101 -1465 1019 -1550 919 -1628C818 -1707 693 -1771 544 -1821C429 -1860 302 -1887 161 -1902"
         "C21 -1917 -147 -1925 -342 -1925H-1338V1925H-377C-288 1925 -208 1923 -137 1920C-65 1918 1 1914 61 1908"
         "C122 1902 178 1895 230 1886C282 1877 331 1867 377 1856C498 1823 608 1779 707 1722"
         "C806 1666 889 1598 958 1520C1027 1441 1080 1352 1117 1252C1155 1153 1174 1044 1174 927"
         "C1174 833 1163 743 1140 656C1119 570 1084 491 1035 418C986 345 922 279 844 221C767 164 672 117 561 78Z"
         "M-155 259C-63 259 16 263 83 272C150 281 211 294 265 311C408 359 513 434 580 535C646 637 679 757 679 896"
         "C679 1037 644 1153 575 1244C506 1334 398 1401 250 1444C177 1466 93 1481 -3 1489C-99 1498 -212 1502 -342 1502"
         "H-869V259Z"
         "M-869 -163V-1502H-302C-168 -1502 -44 -1496 71 -1484C186 -1471 284 -1451 365 -1424C454 -1395 529 -1359 590 -1314"
         "C651 -1268 701 -1218 738 -1163C775 -1109 802 -1051 818 -989C835 -928 843 -866 843 -803C843 -730 834 -661 817 -597"
         "C800 -532 772 -475 733 -424C694 -373 642 -329 577 -291C512 -252 432 -222 337 -201C279 -188 213 -178 140 -173"
         "C66 -166 -26 -163 -135 -163Z",
    "X": "M17 366L1082 1925H1602L297 29L1663 -1925H1136L8 -293H-3L-1131 -1925H-1663L-285 40L-1580 1925H-1064L6 366Z",
    "Y": "M234 -377V-1925H-234V-377L-1636 1925H-1124L-7 55H7L1124 1925H1636Z",
}
BUTTONS = {"B1": ("A", 50.18, 20.07), "B2": ("B", 38.29, 9.60), "B3": ("X", 38.20, 30.10), "B4": ("Y", 26.25, 19.90)}

# The arrows of the directional pad: its middle, and how far the base and the
# tip of each lie from it. The old ones were half a millimeter farther out.
PAD = (-21.19, -0.90)
BASE, TIP, OLD = 6.72, 8.22, 7.84
ARROWS = {"DPadRight": 0, "DPadUp": 90, "DPadLeft": 180, "DPadDown": 270}

# The C: its middle, its outer and inner radius, and half the angle that is
# open on its right.
BOLD = (0.20, -12.05, 1.68, 1.03, 48.0)
SUNK = 0.20                 # how deep it lies, in mm


def letter(button):
    ch, x, z = BUTTONS[button]
    return moved(path(LETTERS[ch], 0.001).buffer(-THINNER, join_style="mitre"), x, z)


def arrow(part):
    """A triangle with three equal sides and slightly round corners."""
    t = np.radians(ARROWS[part])
    half = (TIP - BASE) / 3 ** 0.5
    q = np.array([[BASE, -half], [TIP, 0], [BASE, half]]) @ np.array([[np.cos(t), np.sin(t)], [-np.sin(t), np.cos(t)]])
    return Polygon(q + PAD).buffer(-0.08).buffer(0.08, quad_segs=4)


def bold_c():
    x, z, outer, inner, opening = BOLD
    t = np.radians(np.linspace(opening, 360 - opening, 61))
    ring = [(x + r * np.cos(a), z + r * np.sin(a)) for r, way in ((outer, t), (inner, t[::-1])) for a in way]
    return Polygon(ring).buffer(-0.05).buffer(0.05, quad_segs=3).simplify(FINE)


# ----------------------------------------------------------------------
#  Meshes: triangles of corner rows (x, y, z, normal, u, v)
# ----------------------------------------------------------------------

def load(folder, name):
    v, vt, vn, rows = [], [], [], []
    with open(os.path.join(folder, name), encoding="utf-8") as fh:
        for line in fh:
            t = line.split()
            if not t:
                continue
            if t[0] in ("v", "vt", "vn"):
                {"v": v, "vt": vt, "vn": vn}[t[0]].append([float(x) for x in t[1:4]])
            elif t[0] == "f":
                c = [[int(k) - 1 for k in corner.split("/")] for corner in t[1:]]
                rows += [(c[0], c[i], c[i + 1]) for i in range(1, len(c) - 1)]
    at = np.array(rows)
    return np.concatenate([np.array(v)[at[..., 0]], np.array(vn)[at[..., 2]], np.array(vt)[at[..., 1]][..., :2]], 2)


def save(name, rows, note, picture=False):
    """Write triangles with four decimals, each corner that occurs twice
    once. Only a part that is painted from the picture has places in it."""
    rows = rows.copy()
    rows[..., 3:6] /= np.maximum(np.linalg.norm(rows[..., 3:6], axis=2, keepdims=True), 1e-12)
    rows = np.round(rows.reshape(-1, 8), 4) + 0.0
    lists, at = [], []
    for part in (rows[:, :3], rows[:, 6:8], rows[:, 3:6]):
        u, k = np.unique(part, axis=0, return_inverse=True)
        lists.append(u)
        at.append(k.reshape(-1, 3) + 1)
    faces = [f for f in zip(*at) if len(set(f[0])) == 3]
    with open(os.path.join(MODELS, name), "w", encoding="utf-8", newline="\n") as fh:
        fh.write(f"# {name}\n# {note}, by tools/switch2_pro_signs.py\n")
        for v in lists[0]:
            fh.write("v %.4f %.4f %.4f\n" % tuple(v))
        if picture:
            for v in lists[1]:
                fh.write("vt %.4f %.4f\n" % tuple(v))
        for v in lists[2]:
            fh.write("vn %.4f %.4f %.4f\n" % tuple(v))
        fh.write("o %s\n" % os.path.splitext(name)[0])
        for v, t, n in faces:
            fh.write("f " + " ".join(f"{a}/{b if picture else ''}/{c}" for a, b, c in zip(v, t, n)) + "\n")
    return len(faces)


def across(points, view):
    return points[..., :3] @ np.array([view["right"], view["up"]], float).T


def facets(rows):
    n = np.cross(rows[:, 1, :3] - rows[:, 0, :3], rows[:, 2, :3] - rows[:, 0, :3])
    size = np.linalg.norm(n, axis=1)
    return n / np.maximum(size, 1e-12)[:, None], size / 2


def facing(rows, view, area):
    """The triangles that face the viewer and lie under an area. The shell has
    an inner side too, so only what nothing else covers counts."""
    viewer = np.array(view["viewer"], float)
    flat = across(rows, view)
    x0, y0, x1, y1 = area.buffer(5).bounds
    near = np.nonzero((facets(rows)[0] @ viewer > 0.3)
                      & (flat[..., 0].max(1) > x0) & (flat[..., 0].min(1) < x1)
                      & (flat[..., 1].max(1) > y0) & (flat[..., 1].min(1) < y1))[0]
    a, b, c = (flat[near][:, k] for k in range(3))
    toward = rows[near][..., :3] @ viewer
    size = (a[:, 0] - c[:, 0]) * (b[:, 1] - c[:, 1]) - (b[:, 0] - c[:, 0]) * (a[:, 1] - c[:, 1])
    shapely.prepare(area)
    seen = []
    for i, p, own in zip(near, (a + b + c) / 3, toward.mean(1)):
        if not area.intersects(Polygon(flat[i])):
            continue
        u = ((p[0] - c[:, 0]) * (b[:, 1] - c[:, 1]) - (b[:, 0] - c[:, 0]) * (p[1] - c[:, 1])) / size
        w = ((a[:, 0] - c[:, 0]) * (p[1] - c[:, 1]) - (p[0] - c[:, 0]) * (a[:, 1] - c[:, 1])) / size
        over = np.minimum(np.minimum(u, w), 1 - u - w) > -1e-6
        if own > (u * toward[:, 0] + w * toward[:, 1] + (1 - u - w) * toward[:, 2])[over].max() - 0.05:
            seen.append(i)
    return seen


def triangles(shape):
    """A flat shape as triangles over its own corners."""
    for g in getattr(shape, "geoms", [shape]):
        if g.geom_type == "Polygon" and g.area > 1e-10:
            for t in shapely.constrained_delaunay_triangles(g).geoms:
                yield np.array(t.exterior.coords)[:3]


def on(flat, row, view):
    """Points of the view's picture back on a triangle, with its normal and
    its place in the picture blended from the corners."""
    a, b, c = across(row, view)
    m = np.array([[a[0] - c[0], b[0] - c[0]], [a[1] - c[1], b[1] - c[1]]])
    w = np.linalg.solve(m, (np.asarray(flat) - c).T).T
    return np.column_stack([w, 1 - w.sum(1)]) @ row


def wound(t):
    """The same triangle, turned so that its front is where its normals point."""
    n = np.cross(t[1, :3] - t[0, :3], t[2, :3] - t[0, :3])
    return t[::-1] if n @ t[:, 3:6].sum(0) < 0 else t


def printed(rows, area, view, what):
    """A sign cut out of a part's surface and raised along its normals."""
    out = []
    for i in facing(rows, view, area):
        for t in triangles(area.intersection(Polygon(across(rows[i], view)))):
            q = wound(on(t, rows[i], view))
            sides = np.linalg.norm(np.roll(q[:, :3], 1, 0) - q[:, :3], axis=1)
            if np.linalg.norm(np.cross(q[1, :3] - q[0, :3], q[2, :3] - q[0, :3])) > 2e-4 * sides.max():
                out.append(q)
    out = np.array(out)
    share = shapely.area(shapely.polygons(across(out, view))).sum() / area.area
    if abs(share - 1) > 0.005:
        raise SystemExit(f"{what}: its pieces cover {share:.1%} of the outline")
    n = out[..., 3:6] / np.linalg.norm(out[..., 3:6], axis=2, keepdims=True)
    out[..., :3] += LIFT * n
    return out


def groups(corners):
    """A number for each triangle, the same for all that hang together."""
    at = np.unique(corners.reshape(-1, corners.shape[-1]), axis=0, return_inverse=True)[1].reshape(-1, 3)
    group = np.arange(at.max() + 1)
    while True:
        new = group.copy()
        np.minimum.at(new, at.ravel(), np.repeat(group[at].min(1), 3))
        if (new == group).all():
            return group[at[:, 0]]
        group = new


def connected(rows, seed):
    """The numbers of the triangles that hang together with the one nearest to
    a place, among triangles that face the front."""
    n, size = facets(rows)
    face = np.nonzero((n[:, 1] < -0.8) & (size > 1e-9))[0]
    group = groups(np.round(rows[face][..., :3], 3))
    return face[group == group[np.argmin(np.hypot(*(rows[face][..., [0, 2]].mean(1) - seed).T))]]


def letter_floors(rows):
    """The floors of the letters sunk into a trigger or a grip button. They
    are painted from the lowest strip of the picture. The inside of an R lies
    level with the surface, and its place is still lower."""
    low = np.nonzero(rows[..., 7].max(1) < 0.0147)[0]
    group = groups(np.round(rows[low][..., 6:8], 5))
    top = {g: rows[low[group == g]][..., 7].max() for g in np.unique(group)}
    return rows[low[[top[g] > 0.005 for g in group]]]


def c_button(former):
    """The square button with its thin C gone and the bold one sunk in. The
    middle of its top, all that the old C's edge touches, is laid anew: a
    smooth surface through what surrounds it, with a hole for the C, and in
    the hole a floor and walls."""
    rows = load(former, "CButton.obj")
    floor = connected(rows, (-1.30, -12.07))
    old = shapely.union_all([Polygon(t).buffer(1e-4) for t in rows[floor][..., [0, 2]]]).buffer(0.22)
    n, size = facets(rows)
    black = rows[floor[size[floor].argmax()]][:, 6:8].mean(0)
    x, z = rows[..., 0] - BOLD[0], rows[..., 2] - BOLD[1]
    inside = shapely.contains_xy(old, rows[..., 0], rows[..., 2]) & (rows[..., 1] < rows[floor][..., 1].max() + 0.3)
    top = (n[:, 1] < -0.4)[:, None] & ~inside & (np.maximum(np.abs(x), np.abs(z)) < 2.4)

    # Height, slope and place in the picture over the middle of the top.
    def form(x, z):
        return np.stack([np.ones_like(x), x, z, x * x, x * z, z * z], -1)
    k = np.linalg.lstsq(form(x[top], z[top]), rows[top][:, 1], rcond=None)[0]
    uv = np.linalg.lstsq(np.column_stack([x[top], z[top], np.ones(top.sum())]), rows[top][:, 6:8], rcond=None)[0]

    def laid(flat, sink=0.0, normal=None, place=None):
        x, z = (np.asarray(flat) - BOLD[:2]).T
        n = np.stack([k[1] + 2 * k[3] * x + k[4] * z, -np.ones_like(x), k[2] + k[4] * x + 2 * k[5] * z], -1)
        return np.column_stack([x + BOLD[0], form(x, z) @ k + sink, z + BOLD[1],
                                np.tile(normal, (len(x), 1)) if normal is not None else n,
                                np.tile(place, (len(x), 1)) if place is not None
                                else np.stack([x, z, np.ones_like(x)], -1) @ uv])

    area = bold_c()
    gone = inside.any(1)
    gone[facing(rows, FRONT, area)] = True
    ground = shapely.union_all([p for p in shapely.polygons(rows[gone][..., [0, 2]]) if p.area > 1e-7])
    ground = Polygon(max(getattr(ground, "geoms", [ground]), key=lambda g: g.area).exterior)
    kept = {(round(r[0], 5), round(r[2], 5)): r for r in rows[~gone][n[~gone][:, 1] < -0.4].reshape(-1, 8)}
    out = []
    for t in triangles(ground.difference(area)):
        q = laid(t)
        for i, c in enumerate(t):
            q[i] = kept.get((round(c[0], 5), round(c[1], 5)), q[i])
        out.append(wound(q))
    out += [wound(laid(t, SUNK, place=black)) for t in triangles(area)]
    c = np.array(shapely.geometry.polygon.orient(area).exterior.coords)
    for a, b in zip(c[:-1], c[1:]):
        look = (a[1] - b[1], 0, b[0] - a[0])
        rim, foot = laid([a, b], 0, look, black), laid([a, b], SUNK, look, black)
        out += [wound(np.array([rim[0], rim[1], foot[1]])), wound(np.array([rim[0], foot[1], foot[0]]))]
    return np.concatenate([rows[~gone], out])


# ----------------------------------------------------------------------
#  The picture
# ----------------------------------------------------------------------

def places(rows, size, grow=0):
    """Which points of the picture some triangles are painted from."""
    m = Image.new("L", (size, size))
    draw = ImageDraw.Draw(m)
    for t in rows[..., 6:8] * [size, -size] + [-0.5, size - 0.5]:
        draw.polygon([tuple(p) for p in t], fill=255, outline=255)
    if grow:
        m = m.filter(ImageFilter.MaxFilter(2 * grow + 1))
    return np.asarray(m) > 0


def fill(a, mask):
    """Paint over what a mask covers with what lies around it, blended
    smoothly from the edge inward."""
    ys, xs = np.nonzero(mask)
    y0, y1, x0, x1 = ys.min() - 1, ys.max() + 2, xs.min() - 1, xs.max() + 2
    part, m = a[y0:y1, x0:x1].copy(), mask[y0:y1, x0:x1]
    part[m] = part[~m].mean(0)
    for _ in range(400):
        around = (np.roll(part, 1, 0) + np.roll(part, -1, 0) + np.roll(part, 1, 1) + np.roll(part, -1, 1)) / 4
        part[m] = around[m]
    a[y0:y1, x0:x1] = part


def spread(rows, size):
    """The place on the part for every point of the picture it is painted
    from and a little around it: the points, and x, y and z of each."""
    best = np.full((size, size), -0.35)
    place = np.zeros((size, size, 3))
    for t, corners in zip(rows[..., 6:8] * [size, -size] + [-0.5, size - 0.5], rows[..., :3]):
        m = np.array([t[0] - t[2], t[1] - t[2]]).T
        if abs(np.linalg.det(m)) < 1e-9:
            continue
        low = np.maximum(np.floor(t.min(0) - 1.5), 0).astype(int)
        high = np.minimum(np.ceil(t.max(0) + 1.5), size - 1).astype(int)
        x, y = (k.ravel() for k in np.meshgrid(np.arange(low[0], high[0] + 1), np.arange(low[1], high[1] + 1)))
        w = np.linalg.solve(m, np.stack([x, y]) - t[2][:, None])
        w = np.vstack([w, 1 - w.sum(0)])
        inner = w.min(0)
        k = inner > best[y, x]
        best[y[k], x[k]] = inner[k]
        place[y[k], x[k]] = w[:, k].T @ corners
    at = best > -0.35
    return at, place[at]


def smooth(t):
    t = np.clip(t, 0, 1)
    return t * t * (3 - 2 * t)


def dome(a, rows):
    """The light dome below a stick, and its neck: one smooth light gray that
    goes into the shadow of the well toward its rim. Seen from the front only
    a thin medium gray ring of it shows."""
    middle = (rows[..., [0, 2]].reshape(-1, 2).min(0) + rows[..., [0, 2]].reshape(-1, 2).max(0)) / 2
    at, p = spread(rows, len(a))
    r = np.hypot(p[:, 0] - middle[0], p[:, 2] - middle[1])
    a[at] = DOME + smooth((r - 7.2) / 1.8)[:, None] * (np.array(RIM) - DOME)


SUNKEN = {"Back.obj": (-17.56, 31.42), "Start.obj": (17.77, 31.42), "Special.obj": (8.95, 21.20), "CButton.obj": (-1.30, -12.07)}
BLACK = (7, 7, 8)

# The light gray of the top edge. It was painted pure white.
LIGHT = np.array([204, 205, 209])
FLOOR = (166, 168, 172)     # the letters sunk into the light triggers
GRIP = (13, 14, 15)         # the letters sunk into the two grip buttons
PORT = (12, 12, 13)
TONGUE = (48, 50, 52)
LAMP = (84, 88, 92)         # the charging lamp beside the port
DOME, RIM = np.array([208, 210, 213]), (112, 114, 117)


def main():
    if len(sys.argv) != 2:
        raise SystemExit("usage: python tools/switch2_pro_signs.py FORMER")
    former = sys.argv[1]

    body = load(former, "MainBody.obj")
    for name, first, words in (("Logo.obj", False, TYPE_LINE), ("Logo-First.obj", True, FIRST_LINE)):
        count = save(name, np.concatenate([
            printed(body, logo(first), FRONT, "the logo"), printed(body, oval(), BEHIND, "the oval"),
            printed(body, type_line(words), BEHIND, "the type line")]), "Printed on the front and the back of MainBody.obj")
        print(f"  {name} {count:,} triangles")
    parts = {name: load(former, name + ".obj") for name in (*BUTTONS, *ARROWS)}
    for name, area in [(b, letter(b)) for b in BUTTONS] + [(d, arrow(d)) for d in ARROWS]:
        count = save(f"{name}-Symbol.obj", printed(parts[name], area, FRONT, name), f"Printed on {name}.obj")
        print(f"  {name}-Symbol.obj {count:,} triangles")
    count = save("CButton.obj", c_button(former), "The square button with its C sunk in", picture=True)
    print(f"  CButton.obj {count:,} triangles")

    # The strip behind the top edge reached 0.2 mm into the port and hid its
    # floor.
    with open(os.path.join(former, "WellFill.obj"), encoding="utf-8") as fh:
        strip = fh.read()
    with open(os.path.join(MODELS, "WellFill.obj"), "w", encoding="utf-8", newline="\n") as fh:
        fh.write(strip.replace(" 41.000000\n", " 40.500000\n"))

    was = Image.open(os.path.join(former, ATLAS))
    a = np.asarray(was).astype(float)
    size = was.width

    # The old letters and arrows go: whatever is brighter than its cap near
    # the place of the sign.
    for name, (_, x, z) in BUTTONS.items():
        clean(a, parts[name], (x, z), size)
    for name, turn in ARROWS.items():
        t = np.radians(turn)
        clean(a, parts[name], (PAD[0] + OLD * np.cos(t), PAD[1] + OLD * np.sin(t)), size)

    # The light parts of the top edge are light gray, with the shadows they
    # have. What is dark stays as it is.
    share = np.clip((a - 60) / 195, 0, 1)
    a = np.where(a > 60, 60 + share * (LIGHT - 60), a)

    # The letters sunk into the triggers and the grip buttons.
    for name, color in {"L1": FLOOR, "R1": FLOOR, "Shoulder-Left-Trigger": FLOOR, "Shoulder-Right-Trigger": FLOOR,
                        "GL": GRIP, "GR": GRIP}.items():
        a[places(letter_floors(load(former, name + ".obj")), size, grow=1)] = color

    # The port is a black hole with a dark gray tongue, whose contacts stay as
    # they are, and the lamp beside it is gray.
    x, y, z = body[..., :3].mean(1).T
    hole = (np.abs(x) < 4.75) & (np.abs(y + 0.17) < 1.7) & (z > 38) & (z < 48.75)
    tongue = hole & (np.abs(x) < 2.9) & (np.abs(y + 0.17) < 0.4) & (z > 40.85)
    contacts = hole & (np.abs(x) < 2.9) & (np.abs(np.abs(y + 0.17) - 0.36) < 0.05) & (z > 41.4)
    a[places(body[hole & ~tongue & ~contacts], size)] = PORT
    a[places(body[tongue & ~contacts], size)] = TONGUE
    a[places(body[(np.hypot(x - 11.01, y + 0.17) < 0.72) & (z > 48.3)], size)] = LAMP

    for name in ("LeftStickClick", "RightStickClick"):
        dome(a, load(former, name + ".obj"))

    # Minus, plus, the house and the C are smooth black.
    for name, seed in SUNKEN.items():
        rows = load(former, name)
        a[places(rows[connected(rows, seed)], size, grow=2)] = BLACK
    # Their walls are lines one point high. They were dark red as well.
    a[(a[..., 0] > a[..., 1] + 4) & (a.max(2) < 80)] = BLACK

    Image.fromarray(np.clip(a + 0.5, 0, 255).astype(np.uint8)).save(
        os.path.join(MODELS, ATLAS), "JPEG", qtables=was.quantization, subsampling="4:4:4",
        progressive=True, optimize=True)
    print(f"  {ATLAS} {os.path.getsize(os.path.join(MODELS, ATLAS)):,} bytes")


def clean(a, rows, middle, size, reach=2.7):
    n, _ = facets(rows)
    near = (n[:, 1] < -0.8) & (np.abs(rows[..., [0, 2]].mean(1) - middle).max(1) < reach)
    own = places(rows[near], size)
    bright = a.max(2)
    old = own & (bright > np.median(bright[own]) + 6)
    m = Image.fromarray(old).convert("L").filter(ImageFilter.MaxFilter(5))
    fill(a, np.asarray(m) > 0)


if __name__ == "__main__":
    main()
