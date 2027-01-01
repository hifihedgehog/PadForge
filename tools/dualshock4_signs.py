"""Put the real words, signs and colors on the DualShock 4.

Usage:
    pip install numpy pillow opencv-python shapely
    python tools/dualshock4_signs.py FORMER
    (FORMER is a copy of PadForge.App/3DModels/DS4 as it was before this
     tool ran, with JetBlack and MagmaRed in it. OUT, a second folder, may
     follow. Without it the files in the repository are written.)

What was wrong. The bought model has the layout of a DualShock 4 of the
second version (CUH-ZCT2) and got several things wrong that are printed on
the real one. SHARE and OPTIONS were bold. The symbols, the arrows, EXT and
the headset had colors of their own. The touchpad was plain, and its strip
of light lay too high and was pale at both ends. L1, L2, R1 and R2 were
light. SONY was a fifth too narrow. The label on the back carried a PS sign
and a company name in place of what the real label says. The buttons, the
directional keys and the sticks were mid gray, and the Magma Red shell had
the red of a signal lamp on both halves.

Where the numbers come from. Shapes, places and colors were measured in
Sony's own pictures of the two colorways from the front and from the top
edge, and checked in photos. The label was read and measured in a sharp
photo of the back of a CUH-ZCT2U. Its serial number is left out, and the
bars in its middle say the model's name in place of that number.

What is written. Decal.obj gets four new plates: SHARE, OPTIONS, SONY and
the strip of light are cut out of the surface below them again, because the
old plates were too small for the real words or lay in the wrong place.
Each keeps its own box in Decal.png, so nothing in the layout moves. The
two Decal.png get the words, signs and colors. The two Body.jpg get the
colors of the buttons, sticks and shell, the black gap around the buttons
and the sticks, the dots of the touchpad, the grain of the rubber and the
glow of the light bar, and lose a dark patch on the Jet Black back. The
space between the parts was black and shone in at their edges as seams and
specks. It takes the color of the nearest part. Both pictures are saved
with the tables they were saved with before, so that every place that is
not painted stays as it was.

The words are drawn with Segoe UI, whose letters are the nearest to
Sony's own typeface among the fonts of Windows. Each word is fitted to
the measured width and height.
"""
import os
import struct
import sys
import zlib

import cv2
import numpy as np
import shapely
from PIL import Image, ImageDraw, ImageFont
from shapely.geometry import Polygon

PROJ_ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
MODELS = os.path.join(PROJ_ROOT, "PadForge.App", "3DModels", "DS4")
SIZE = 2048                 # of both pictures
LIFT = 0.08                 # how far a plate stands above its part, in mm

FONTS = os.path.join(os.environ.get("WINDIR", "C:/Windows"), "Fonts")
THIN, PLAIN, BOLD = (os.path.join(FONTS, f) for f in ("segoeuil.ttf", "segoeui.ttf", "segoeuib.ttf"))

# ----------------------------------------------------------------------
#  Measured places. Millimeters of the model, x to the right and z to the
#  top edge, as seen from the front.
# ----------------------------------------------------------------------

# left, right, top and bottom of the capital letters
WORDS = {"SHARE": (-38.92, -30.73, 23.25, 21.83), "OPTIONS": (30.03, 41.17, 23.25, 21.83)}
THICKER = 0.02              # what a stroke of the thin font gains on each side
STRIP = (-23.65, 23.75, 20.40, 19.48)       # the strip of light: left, right, top, bottom
SONY_WIDTH = 12.85                          # of the word on the back, the old one had 10.0
DOTS = dict(across=37, down=17, dx=1.456, dz=1.375, top=18.24, r=0.22)     # soft: r is where a third of the light is left
BEND = (21.4, 19.6)                         # from here to here the touchpad turns from the top edge to the front

# The plates: the part they lie on, the directions to the right and to the
# top of their picture, the middle and the size of the plate in these two
# directions, and the box in Decal.png they show (left, top, right, bottom).
SLOPE = np.array([0.0, 0.447, 0.894])       # out of the edge that carries SONY
FRONT = ((1, 0, 0), (0, 0, 1))
PLATES = {
    "SHARE": ("MainBody.obj", FRONT, (-34.83, 22.34), (8.80, 2.10), (1689, 271, 1976, 372)),
    "OPTIONS": ("MainBody.obj", FRONT, (35.60, 22.34), (11.75, 2.10), (1626, 736, 1993, 836)),
    "strip": ("Screen.obj", FRONT, (0.05, 19.94), (49.0, 1.80), (115, 27, 1922, 152)),
    "SONY": ("MainBodyBack.obj", ((-1, 0, 0), (0, -0.894, 0.447)), (0.0, 11.55), (13.60, 2.90), (1216, 259, 1604, 376)),
}
OLD_PLATES = {"SHARE": (1689, 271), "OPTIONS": (1626, 736), "strip": (115, 27), "SONY": (1216, 259)}

# ----------------------------------------------------------------------
#  Colors. A face that looks at the reader shows its picture's color.
# ----------------------------------------------------------------------

SYMBOLS = {                 # box in Decal.png, color
    "triangle": ((960, 382, 1366, 788), (28, 204, 211)),
    "square": ((21, 157, 426, 562), (212, 167, 211)),
    "circle": ((597, 187, 1002, 593), (255, 125, 133)),
    "cross": ((1210, 1112, 1615, 1517), (146, 185, 231)),
}
CIRCLE = (798.7, 389.3, 133.0, 17.0)        # middle, outer radius and line. It was a tenth too large
ARROWS = ((1376, 501, 1570, 656), (1608, 496, 1802, 652), (1831, 497, 2026, 653), (698, 614, 892, 770))
FAINT = ((733, 1196, 1199, 1314),)          # EXT and the headset
SHOULDERS = ((272, 625, 474, 760), (246, 1186, 430, 1318), (930, 920, 1088, 1052), (834, 1464, 1008, 1598))
SONY = (1216, 259, 1604, 376)
SONY_LETTERS = (1228, 284, 1593, 350)       # the letters in the former picture
USB = (1323, 1572, 1569, 1660)
LABEL = (0, 1660, 2048, 2048)

LOOK = {
    "JetBlack": dict(word=(188, 190, 196), arrow=(55, 56, 60), faint=(52, 53, 57), sony=(150, 151, 158), usb=(50, 50, 52)),
    "MagmaRed": dict(word=(253, 190, 184), arrow=(242, 86, 83), faint=(233, 84, 82), sony=(192, 98, 96), usb=(166, 38, 37)),
}
STEPS = 8                   # between ink and ground, which keeps the file small
ENGRAVED = (14, 14, 16)                     # L1, L2, R1, R2
LABEL_INK, LABEL_BARS = (132, 135, 143), (178, 182, 191)
GLOW = ((53, 121, 236), (12, 56, 146))      # the strip of light in its middle and at its ends

GRAY, STICK_GRAY = 0.615, 0.70              # the buttons and keys, and the sticks, against the former mid gray
PARTS = ("B1", "B2", "B3", "B4", "DPadUp", "DPadDown", "DPadLeft", "DPadRight", "Back", "Start", "L1", "R1",
         "Shoulder-Left-Trigger", "Shoulder-Right-Trigger", "Shoulder-Left-Middle", "Shoulder-Right-Middle",
         "LeftStickClick", "RightStickClick", "Joystick-Left-Ring", "Joystick-Right-Ring")
RED_FRONT, RED_BACK = (214, 52, 54), (150, 30, 29)      # the two halves of the Magma Red shell
STAIN = (420, 1927, 448, 1951)              # a dark patch on the Jet Black back that is on no real one
PAD_EDGE, PAD, DOT = (36, 36, 39), (21, 22, 25), (88, 89, 92)
GAPS = {"B1": 0.45, "B2": 0.45, "B3": 0.45, "B4": 0.45, "Back": 0.35, "Start": 0.35,     # the black gap around a button, in mm
        "Joystick-Left-Ring": 0.8, "Joystick-Right-Ring": 0.8}
GAP_COLOR = (9, 9, 11)


# ----------------------------------------------------------------------
#  Meshes
# ----------------------------------------------------------------------

def load(path):
    """A mesh as triangle corners: positions, picture places in pixels and
    normals, (n, 3, 3), (n, 3, 2) and (n, 3, 3)."""
    v, vt, vn, at = [], [], [], []
    with open(path, encoding="utf-8") as fh:
        for line in fh:
            if line.startswith("v "):
                v.append([float(x) for x in line.split()[1:4]])
            elif line.startswith("vt "):
                vt.append([float(x) for x in line.split()[1:3]])
            elif line.startswith("vn "):
                vn.append([float(x) for x in line.split()[1:4]])
            elif line.startswith("f "):
                c = [[int(i) - 1 for i in tok.split("/")] for tok in line.split()[1:]]
                at += [(c[0], c[i], c[i + 1]) for i in range(1, len(c) - 1)]
    at = np.array(at)
    uv = np.array(vt)[at[..., 1]]
    return np.array(v)[at[..., 0]], np.stack([uv[..., 0], 1 - uv[..., 1]], -1) * SIZE, np.array(vn)[at[..., 2]]


def plate(part, axes, middle, size, box):
    """A rectangle cut out of a part's surface and raised along the
    surface's normals, with its picture places."""
    p, _, n = load(part)
    axes = np.array(axes, float)
    viewer = np.cross(axes[0], axes[1])
    fn = np.cross(p[:, 1] - p[:, 0], p[:, 2] - p[:, 0])
    fn /= np.maximum(np.linalg.norm(fn, axis=1, keepdims=True), 1e-12)
    toward = np.sign(np.einsum("ij,ij->i", fn, n.mean(axis=1))) * (fn @ viewer)
    flat = p @ axes.T
    (cx, cy), (w, h) = middle, size
    area = shapely.box(cx - w / 2, cy - h / 2, cx + w / 2, cy + h / 2)
    near = [i for i in np.nonzero((toward > 0.25)
                                  & (flat[..., 0].max(1) > cx - w / 2) & (flat[..., 0].min(1) < cx + w / 2)
                                  & (flat[..., 1].max(1) > cy - h / 2) & (flat[..., 1].min(1) < cy + h / 2))[0]
            if area.intersection(Polygon(flat[i])).area > 1e-7]
    # Only the outermost layer. The touchpad has three, one behind the other.
    def depth(i, at):
        a, b, c = flat[i]
        w = np.linalg.solve(np.array([[a[0] - c[0], b[0] - c[0]], [a[1] - c[1], b[1] - c[1]]]), at - c)
        w = np.array([w[0], w[1], 1 - w.sum()])
        return w @ (p[i] @ viewer) if w.min() > -1e-6 else -np.inf

    points, places, normals, covered = [], [], [], 0.0
    for i in near:
        cut = area.intersection(Polygon(flat[i]))
        inside = np.array(cut.centroid.coords[0])
        if max(depth(j, inside) for j in near) > depth(i, inside) + 0.2:
            continue
        a, b, c = flat[i]
        m = np.linalg.inv(np.array([[a[0] - c[0], b[0] - c[0]], [a[1] - c[1], b[1] - c[1]]]))
        for g in shapely.constrained_delaunay_triangles(cut).geoms:
            q = np.array(g.exterior.coords)[:3]
            if g.area < 1e-6:
                continue
            wgt = (m @ (q - c).T).T
            wgt = np.column_stack([wgt, 1 - wgt.sum(1)])
            nn = wgt @ n[i]
            nn /= np.linalg.norm(nn, axis=1, keepdims=True)
            pp = wgt @ p[i] + LIFT * nn
            if np.dot(np.cross(pp[1] - pp[0], pp[2] - pp[0]), nn.sum(0)) < 0:
                q, nn, pp = q[::-1], nn[::-1], pp[::-1]
            points.append(pp)
            normals.append(nn)
            places.append(np.column_stack([box[0] + (q[:, 0] - (cx - w / 2)) / w * (box[2] - box[0]),
                                           box[1] + ((cy + h / 2) - q[:, 1]) / h * (box[3] - box[1])]))
            covered += g.area
    if abs(covered / area.area - 1) > 0.01:
        raise SystemExit(f"{os.path.basename(part)}: the plate covers {covered / area.area:.1%} of its box")
    return np.array(points), np.array(places), np.array(normals)


def pieces(p):
    """The number of the connected piece each triangle belongs to."""
    seen, up = {}, []

    def root(a):
        while up[a] != a:
            up[a] = up[up[a]]
            a = up[a]
        return a

    ids = []
    for t in p.round(4):
        row = []
        for c in map(tuple, t):
            if c not in seen:
                seen[c] = len(up)
                up.append(len(up))
            row.append(seen[c])
        for c in row[1:]:
            up[root(c)] = root(row[0])
        ids.append(row[0])
    return np.array([root(i) for i in ids])


def write_obj(path, name, groups):
    """Triangle corners as Wavefront text, each corner written once."""
    v, vt, vn, faces = {}, {}, {}, []
    for p, uv, n in groups:
        uv = np.stack([uv[..., 0] / SIZE, 1 - uv[..., 1] / SIZE], -1)
        for t in range(len(p)):
            row = []
            for k in range(3):
                a = v.setdefault("%.4f %.4f %.4f" % tuple(p[t, k] + 0.0), len(v) + 1)
                b = vt.setdefault("%.5f %.5f" % tuple(uv[t, k] + 0.0), len(vt) + 1)
                c = vn.setdefault("%.3f %.3f %.3f" % tuple(n[t, k] + 0.0), len(vn) + 1)
                row.append((a, b, c))
            if len({r[0] for r in row}) == 3:
                faces.append(row)
    with open(path, "w", encoding="utf-8", newline="\n") as fh:
        fh.write("# Printed signs of the DualShock 4, by tools/dualshock4_signs.py\n")
        fh.write(f"o {name}\n")
        for key, rows in (("v", v), ("vt", vt), ("vn", vn)):
            for r in rows:
                fh.write(f"{key} {r}\n")
        fh.write("s 1\n")
        for f in faces:
            fh.write("f " + " ".join("%d/%d/%d" % c for c in f) + "\n")
    return len(faces)


def places(mesh, box=None, fine=1):
    """Where each pixel of the picture lies on a mesh: (h, w, 3) in
    millimeters, not a number where the mesh does not reach."""
    p, uv, _ = mesh
    x0, y0, x1, y1 = box or (0, 0, SIZE, SIZE)
    w, h = (x1 - x0) * fine, (y1 - y0) * fine
    out = np.full((h, w, 3), np.nan)
    for t, q in zip(p, (uv - (x0, y0)) * fine):
        lo = np.maximum(np.floor(q.min(0) - 0.5).astype(int), 0)
        hi = np.minimum(np.ceil(q.max(0) + 0.5).astype(int), (w, h))
        if (hi <= lo).any():
            continue
        m = np.array([[q[0, 0] - q[2, 0], q[1, 0] - q[2, 0]], [q[0, 1] - q[2, 1], q[1, 1] - q[2, 1]]])
        det = m[0, 0] * m[1, 1] - m[0, 1] * m[1, 0]
        if abs(det) < 1e-12:
            continue
        gx, gy = np.meshgrid(np.arange(lo[0], hi[0]) + 0.5 - q[2, 0], np.arange(lo[1], hi[1]) + 0.5 - q[2, 1])
        a = (m[1, 1] * gx - m[0, 1] * gy) / det
        b = (m[0, 0] * gy - m[1, 0] * gx) / det
        c = 1 - a - b
        on = (a > -1e-6) & (b > -1e-6) & (c > -1e-6)
        out[lo[1]:hi[1], lo[0]:hi[0]][on] = a[on, None] * t[0] + b[on, None] * t[1] + c[on, None] * t[2]
    return out


# ----------------------------------------------------------------------
#  Drawing
# ----------------------------------------------------------------------

def word(text, font, width, height, thicker=0.0):
    """A word drawn large, and what makes its ink `width` pixels wide and
    its capitals `height` pixels high: the picture, the two scales, the
    margin around the ink and the row of the base line."""
    big = 220
    f = ImageFont.truetype(font, big)
    cap = -f.getbbox("H", anchor="ls")[1]
    x0, y0, x1, y1 = f.getbbox(text, anchor="ls")
    kx, ky = width / (x1 - x0), height / cap
    pad = 12
    im = Image.new("L", (x1 - x0 + 2 * pad, y1 - y0 + 2 * pad), 0)
    ImageDraw.Draw(im).text((pad - x0, pad - y0), text, fill=255, font=f, anchor="ls")
    a = np.asarray(im).astype(np.float32) / 255
    if thicker:                                 # in pixels of the result
        r = max(1, int(round(thicker / ky)))
        a = cv2.dilate(a, cv2.getStructuringElement(cv2.MORPH_ELLIPSE, (2 * r + 1, 2 * r + 1)))
    return a, kx, ky, pad, pad - y0


def lay_word(sheet, text, font, left, right, cap, base, thicker=0.0):
    """Lays a word on a sheet of coverage by its measured box. The large
    drawing is blurred by the size of a target pixel first, so that each
    sample is an average."""
    a, kx, ky, pad, line = word(text, font, right - left, base - cap, thicker)
    m = np.array([[kx, 0, left - pad * kx + kx / 2 - 0.5], [0, ky, base - line * ky + ky / 2 - 0.5]])
    a = cv2.blur(a, (max(1, int(round(1 / kx))), max(1, int(round(1 / ky)))))
    np.maximum(sheet, cv2.warpAffine(a, m, sheet.shape[::-1], flags=cv2.INTER_LINEAR), out=sheet)


def drawn(shape, polygons, holes=(), fine=8):
    """Polygons in pixels as coverage."""
    h, w = shape
    im = Image.new("L", (w * fine, h * fine), 0)
    d = ImageDraw.Draw(im)
    for q in polygons:
        d.polygon([(x * fine, y * fine) for x, y in q], fill=255)
    for q in holes:
        d.polygon([(x * fine, y * fine) for x, y in q], fill=0)
    return np.asarray(im).astype(np.float32).reshape(h, fine, w, fine).mean((1, 3)) / 255


def ring(x, y, r, n=96):
    t = np.arange(n) * 2 * np.pi / n
    return np.column_stack([x + r * np.cos(t), y + r * np.sin(t)])


def bow(x, y, r, a0, a1, n=48):
    """A part of a circle, degrees counted clockwise from the right."""
    t = np.radians(np.linspace(a0, a1, n))
    return np.column_stack([x + r * np.cos(t), y + r * np.sin(t)])


# ----------------------------------------------------------------------
#  The label on the back
# ----------------------------------------------------------------------

WIDE, HIGH = 1810.0, 300.0  # the label in the photo, in its pixels. All places below are in them

CODE128 = (
    "212222 222122 222221 121223 121322 131222 122213 122312 132212 221213 221312 231212 112232 122132 122231 113222 "
    "123122 123221 223211 221132 221231 213212 223112 312131 311222 321122 321221 312212 322112 322211 212123 212321 "
    "232121 111323 131123 131321 112313 132113 132311 211313 231113 231311 112133 112331 132131 113123 113321 133121 "
    "313121 211331 231131 213113 213311 213131 311123 311321 331121 312113 312311 332111 314111 221411 431111 111224 "
    "111422 121124 121421 141122 141221 112214 112412 122114 122411 142112 142211 241211 221114 413111 241112 134111 "
    "111242 121142 121241 114212 124112 124211 411212 421112 421211 212141 214121 412121 111143 111341 131141 114113 "
    "114311 411113 411311 113141 114131 311141 411131 211412 211214 211232").split() + ["2331112"]


def bars(text):
    """The widths of the bars and gaps that say a text in Code 128."""
    code = [104] + [ord(c) - 32 for c in text]
    code += [(code[0] + sum(i * c for i, c in enumerate(code) if i)) % 103, 106]
    return [int(w) for c in code for w in CODE128[c]]


def label(sony, fine=3):
    """Everything printed on the label, as coverage and as the coverage of
    the bars, `fine` pixels for one of the photo."""
    w, h = int(WIDE * fine), int(HIGH * fine)
    ink, light = np.zeros((h, w), np.float32), np.zeros((h, w), np.float32)

    def text(t, left, right, cap, base, font=PLAIN, thicker=0.0):
        lay_word(ink, t, font, left * fine, right * fine, cap * fine, base * fine, thicker * fine)

    def shape(polygons, holes=()):
        np.maximum(ink, drawn((h, w), [np.asarray(q) * fine for q in polygons],
                              [np.asarray(q) * fine for q in holes], fine=2), out=ink)

    def bar(x0, y0, x1, y1):
        return [(x0, y0), (x1, y0), (x1, y1), (x0, y1)]

    def frame(x0, y0, x1, y1, line):
        shape([bar(x0, y0, x1, y1)], [bar(x0 + line, y0 + line, x1 - line, y1 - line)])

    text("MODEL CUH-ZCT2U", 27.4, 386.9, 17.8, 46.2, thicker=0.4)
    text("A", 420.0, 435.8, 28.3, 46.2, thicker=0.3)
    # The word SONY is the one of the former picture.
    sh, sw = sony.shape
    x0, x1, y0, y1 = 753.7, 1045.6, 15.8, 66.6
    m = np.array([[(x1 - x0) * fine / sw, 0, x0 * fine], [0, (y1 - y0) * fine / sh, y0 * fine]])
    np.maximum(ink, cv2.warpAffine(sony, m, (w, h), flags=cv2.INTER_CUBIC).clip(0, 1), out=ink)
    shape([ring(1082.4, 40.2, 30.0)], [ring(1082.4, 40.2, 26.8)])
    text("R", 1071.5, 1095.5, 25.2, 54.6, thicker=0.6)
    text("WIRELESS CONTROLLER", 1330.3, 1777.7, 16.7, 45.2, thicker=0.4)

    row = dict(cap=76.8, base=97.4)
    for t, a, b in (("5V", 27.4, 60.6), ("800mA", 104.3, 202.7), ("IFT No", 222.7, 306.4), (":", 313.6, 318.2),
                    ("RCPSOCU16-0700", 326.4, 564.8), ("FCC ID", 586.9, 668.5), (":", 678.8, 683.4),
                    ("AK8CUHZCT2A", 692.2, 895.8), ("IC", 916.6, 940.8), (":", 948.0, 952.6),
                    ("409B-CUHZCT2A", 961.9, 1192.9), ("ANATEL", 1212.9, 1316.6), (":", 1323.3, 1327.9),
                    ("03188-17-06223", 1336.6, 1548.2), ("CNC ID", 1570.3, 1660.8), (":", 1669.0, 1673.6),
                    ("C-17771", 1682.9, 1779.8)):
        text(t, a, b, row["cap"], row["base"], thicker=0.15)
    shape([bar(67.4, 82.4, 97.4, 84.9)] + [bar(67.4 + i * 11.0, 89.2, 75.4 + i * 11.0, 91.7) for i in range(3)])
    text("Sony Interactive Entertainment Inc.", 561.0, 1243.0, 115.2, 145.2, thicker=0.3)

    # CONATEL: a disc cut along a slant with a bar above it, over the name
    frame(24.8, 164.1, 162.2, 281.2, 1.8)
    shape([bar(24.8, 246.9, 162.2, 248.7)])
    shape([[(61.6, 186.2), (54.0, 191.0), (48.0, 197.5), (44.9, 205.0), (45.2, 212.5), (48.6, 219.6), (55.0, 226.0),
            (65.0, 231.6), (78.0, 235.2), (92.2, 236.2), (106.0, 235.0), (117.0, 232.4), (126.0, 229.0), (133.2, 225.2)],
           [(71.1, 184.1), (88.0, 176.3), (92.0, 175.6), (96.0, 176.6), (140.0, 199.9), (114.8, 201.5)]])
    text("CONATEL", 30.6, 154.3, 255.6, 274.4, BOLD)
    text("4-698-771-23 F2", 213.7, 429.0, 166.7, 187.3, thicker=0.15)
    text("NR:2017-07-I-0000209", 170.0, 429.0, 215.2, 235.2, thicker=0.15)
    text("MADE IN CHINA", 212.0, 426.9, 263.0, 283.6, thicker=0.15)

    frame(437.4, 162.0, 1367.2, 283.8, 1.8)
    widths = bars("CUH-ZCT2U")
    x, unit, on = 523.7, (1276.1 - 523.7) / sum(widths), True
    for b in widths:
        if on:
            np.maximum(light, drawn((h, w), [np.array(bar(x + 0.6, 180.0, x + b * unit - 0.6, 236.2)) * fine], fine=2), out=light)
        x, on = x + b * unit, not on

    # FCC: an F whose arms run into two C, one inside the other
    x, y, r = 1475.5, 152.0, 40.3
    outer = [np.concatenate([bow(x, y, r, 47, 313), bow(x, y, r - 11.6, 313, 47)])]
    inner = [np.concatenate([bow(x, y, 23.2, 44, 316), bow(x, y, 12.2, 316, 44)])]
    shape([bar(1403.0, 128.0, 1414.5, 192.5)]
          + [np.concatenate([bow(1421.0, 129.6, 18.0, 180, 270), [(1448.0, 111.6), (1448.0, 123.4)], bow(1421.0, 129.6, 6.4, 270, 180)])]
          + [bar(1410.0, 145.0, 1436.0, 156.4)] + outer + inner)
    shape([ring(1576.6, 151.5, 39.6)], [ring(1576.6, 151.5, 37.4)])
    text("BC", 1558.8, 1596.1, 139.9, 163.6, thicker=0.2)
    shape([ring(1696.6, 151.5, 39.6)], [ring(1696.6, 151.5, 31.0)])
    text("U", 1677.5, 1697.5, 128.5, 161.0, BOLD)
    text("L", 1700.0, 1715.0, 141.5, 172.0, BOLD)
    text("C", 1639.3, 1650.8, 153.0, 173.0, BOLD)
    text("US", 1741.9, 1769.3, 151.5, 171.5, BOLD)
    text("LISTED", 1660.3, 1733.5, 195.2, 215.2, BOLD)
    text("ACCESSORY", 1616.6, 1778.7, 227.3, 247.8, thicker=0.15)
    text("I.T.E.E73362", 1621.9, 1774.5, 261.5, 282.0, thicker=0.15)

    # NOM between two bars, and the arrows of NYCE around a square
    shape([bar(1404.0, 203.6, 1498.7, 210.4), bar(1404.0, 276.7, 1498.7, 283.6)])
    text("NOM", 1404.0, 1498.7, 219.9, 268.8, BOLD, thicker=0.8)
    line = 2.0
    shape([bar(1522.4, 210.0, 1548.0, 210.0 + line), bar(1522.4, 210.0, 1522.4 + line, 226.0),
           bar(1568.0, 210.0, 1581.5, 210.0 + line), bar(1581.5 - line, 210.0, 1581.5, 238.0),
           bar(1522.4, 243.0, 1522.4 + line, 262.5), bar(1522.4, 262.5 - line, 1581.5, 262.5),
           bar(1581.5 - line, 257.0, 1581.5, 262.5)])
    shape([[(1515.0, 234.0), (1528.0, 225.0), (1528.0, 243.0)], bar(1528.0, 228.6, 1555.0, 232.0), bar(1528.0, 236.0, 1555.0, 239.4),
           [(1562.0, 201.5), (1552.5, 215.0), (1571.5, 215.0)], bar(1556.4, 215.0, 1559.8, 240.0), bar(1564.2, 215.0, 1567.6, 240.0),
           [(1589.0, 248.0), (1576.0, 239.0), (1576.0, 257.0)], bar(1549.0, 242.6, 1576.0, 246.0), bar(1549.0, 250.0, 1576.0, 253.4)])
    text("NYCE", 1522.4, 1581.9, 266.7, 282.0, BOLD)
    return ink, light


# ----------------------------------------------------------------------
#  Decal.png
# ----------------------------------------------------------------------

def paint_decal(former, look, label_at, ink):
    a = np.asarray(Image.open(former).convert("RGBA")).copy()

    def color(box, rgb):
        x0, y0, x1, y1 = box
        a[y0:y1, x0:x1, :3] = rgb

    def show(box, cover, rgb):
        """A new sign in place of all that was in a box."""
        x0, y0, x1, y1 = box
        a[y0:y1, x0:x1, :3] = rgb
        a[y0:y1, x0:x1, 3] = (np.round(np.clip(cover, 0, 1) * STEPS) * 255 / STEPS + 0.5).astype(np.uint8)

    for box, rgb in SYMBOLS.values():
        color(box, rgb)
    x, y, r, line = CIRCLE
    box = SYMBOLS["circle"][0]
    gy, gx = np.mgrid[box[1]:box[3], box[0]:box[2]] + 0.5
    show(box, np.clip(line / 2 - np.abs(np.hypot(gx - x, gy - y) - r + line / 2) + 0.5, 0, 1), SYMBOLS["circle"][1])
    for box in ARROWS:
        color(box, look["arrow"])
    for box in FAINT:
        color(box, look["faint"])
    for box in SHOULDERS:
        color(box, ENGRAVED)

    # SHARE and OPTIONS
    for text, (left, right, cap, base) in WORDS.items():
        _, _, (cx, cz), (w, h), box = PLATES[text]
        kx, kz = (box[2] - box[0]) / w, (box[3] - box[1]) / h
        sheet = np.zeros((box[3] - box[1], box[2] - box[0]), np.float32)
        lay_word(sheet, text, THIN, (left - cx + w / 2) * kx, (right - cx + w / 2) * kx,
                 (cz + h / 2 - cap) * kz, (cz + h / 2 - base) * kz, thicker=THICKER * kz)
        show(box, sheet, look["word"])

    # The strip of light: deep blue, brighter in the middle, with round ends
    _, _, (cx, cz), (w, h), box = PLATES["strip"]
    left, right, top, bottom = STRIP
    fine = 4
    gx = cx - w / 2 + (np.arange((box[2] - box[0]) * fine) + 0.5) / fine * w / (box[2] - box[0])
    gz = cz + h / 2 - (np.arange((box[3] - box[1]) * fine) + 0.5) / fine * h / (box[3] - box[1])
    r = (top - bottom) / 2
    away = np.hypot(np.maximum(np.maximum(left + r - gx, gx - right + r), 0)[None, :], (gz - (top + bottom) / 2)[:, None])
    cover = (away < r).astype(np.float32).reshape(box[3] - box[1], fine, box[2] - box[0], fine).mean((1, 3))
    t = np.clip(np.abs(gx.reshape(-1, fine).mean(1)) / 23.7, 0, 1)[:, None] ** 1.5
    show(box, cover, (np.array(GLOW[0]) * (1 - t) + np.array(GLOW[1]) * t + 0.5).astype(np.uint8)[None])

    # SONY, larger, without the ground it used to bring along
    _, _, _, (w, h), box = PLATES["SONY"]
    letters = sony_letters(former)
    sh, sw = letters.shape
    kx, ky = (box[2] - box[0]) / w, (box[3] - box[1]) / h
    lw, lh = SONY_WIDTH * kx, SONY_WIDTH * sh / sw * ky
    m = np.array([[lw / sw, 0, (box[2] - box[0] - lw) / 2], [0, lh / sh, (box[3] - box[1] - lh) / 2]])
    show(box, cv2.warpAffine(letters, m, (box[2] - box[0], box[3] - box[1]), flags=cv2.INTER_CUBIC).clip(0, 1), look["sony"])
    color(USB, look["usb"])

    # The label. Its plate bends, so each pixel asks where it lies on it.
    x0, y0, x1, y1 = LABEL
    at = label_at
    on = ~np.isnan(at[..., 0])
    lo, hi = np.nanmin(at, (0, 1)), np.nanmax(at, (0, 1))
    fh, fw = ink[0].shape
    u = ((hi[0] - at[..., 0]) / (hi[0] - lo[0]) * fw - 0.5).astype(np.float32)
    v = ((hi[2] - at[..., 2]) / (hi[2] - lo[2]) * fh - 0.5).astype(np.float32)
    ground = a[y0:y1, x0:x1].astype(np.float32)
    ground[on, :3] = np.array([41, 42, 45], np.float32)
    for cover, rgb in zip(ink, (LABEL_INK, LABEL_BARS)):
        c = cv2.remap(cv2.blur(cover, (3, 3)), np.nan_to_num(u), np.nan_to_num(v), cv2.INTER_LINEAR)[on][:, None]
        c = np.round(c * STEPS) / STEPS
        ground[on, :3] = ground[on, :3] * (1 - c) + np.array(rgb, np.float32) * c
    a[y0:y1, x0:x1] = np.clip(ground + 0.5, 0, 255).astype(np.uint8)
    return a


def write_png(path, a):
    """A PNG without filters. Flat art packs about a tenth smaller than with
    the filters a library picks by itself."""
    h, w = a.shape[:2]
    rows = np.concatenate([np.zeros((h, 1), np.uint8), a.reshape(h, -1)], 1).tobytes()

    def chunk(kind, data):
        return struct.pack(">I", len(data)) + kind + data + struct.pack(">I", zlib.crc32(kind + data))

    with open(path, "wb") as fh:
        fh.write(b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", struct.pack(">IIBBBBB", w, h, 8, 6, 0, 0, 0))
                 + chunk(b"IDAT", zlib.compress(rows, 9)) + chunk(b"IEND", b""))


def sony_letters(former):
    """The word SONY of the former picture as coverage, cut to its letters."""
    a = np.asarray(Image.open(former).convert("RGB")).astype(np.float32)
    x0, y0, x1, y1 = SONY_LETTERS
    q = a[y0:y1, x0:x1].mean(2)
    lo, hi = q.min(), q.max()
    q = np.clip((q - lo) / (hi - lo), 0, 1)
    on = q > 0.5
    ys, xs = np.nonzero(on.any(1))[0], np.nonzero(on.any(0))[0]
    return q[ys[0]:ys[-1] + 1, xs[0]:xs[-1] + 1]


# ----------------------------------------------------------------------
#  Body.jpg
# ----------------------------------------------------------------------

def grain(shape, size, seed):
    """Smooth random bumps about `size` pixels across, between -1 and 1."""
    r = np.random.RandomState(seed).standard_normal(shape).astype(np.float32)
    g = cv2.GaussianBlur(r, (0, 0), size * 0.32) - cv2.GaussianBlur(r, (0, 0), size * 0.75)
    return np.clip(g / (2.2 * g.std()), -1, 1)


def owners(at):
    """Which part each pixel of Body.jpg belongs to: 1 the buttons and
    sticks, 2 and 3 the two halves of the shell, 4 the rest and 0 no
    part."""
    owner = np.zeros((SIZE, SIZE), np.uint8)
    for n, places_of in at.items():
        on = ~np.isnan(places_of[..., 0]) & (owner == 0)
        owner[on] = 1 if n in PARTS else 2 if n == "MainBody" else 3 if n == "MainBodyBack" else 4
    return owner


def paint_body(former, meshes, on_part, owner, red):
    im = Image.open(former)
    a = np.asarray(im.convert("RGB")).astype(np.float32)

    # A patch left behind on the back gets the color around it
    x0, y0, x1, y1 = STAIN
    if a[y0:y1, x0:x1].min() < a[y0, x0:x1].min() - 6:
        a[y0:y1, x0:x1] = np.median(np.concatenate([a[y0, x0:x1], a[y1 - 1, x0:x1]]), 0)

    # The shell of Magma Red, each half in its own red
    if red:
        r = a[..., 0].copy()
        shell = (r - np.maximum(a[..., 1], a[..., 2]) > 0.35 * r) & (r > 12)
        for on, former_red, new in ((shell & (owner != 3), 255.0, RED_FRONT), (shell & (owner == 3), 245.0, RED_BACK)):
            a[on] = (r[on] / former_red)[:, None] * np.array(new, np.float32)

    # Buttons, keys, sticks: dark gray
    gray = a.max(2) - a.min(2) < 24
    stick = ~np.isnan(on_part["Joystick-Left-Ring"][..., 0]) | ~np.isnan(on_part["Joystick-Right-Ring"][..., 0])
    a[(owner == 1) & gray & ~stick] *= GRAY
    a[stick & gray] *= STICK_GRAY

    # The gap around the buttons and the sticks is black
    at = on_part["MainBody"]
    for n, gap in GAPS.items():
        outline = shapely.convex_hull(shapely.multipoints(meshes[n][0].reshape(-1, 3)[:, [0, 2]]))
        x0, z0, x1, z1 = outline.buffer(1.0).bounds
        with np.errstate(invalid="ignore"):
            on = (at[..., 0] > x0) & (at[..., 0] < x1) & (at[..., 2] > z0) & (at[..., 2] < z1) & (at[..., 1] < 0)
        away = shapely.distance(outline, shapely.points(at[on][:, 0], at[on][:, 2]))
        dark = np.clip((gap - away) / 0.15 + 0.5, 0, 1)[:, None]
        a[on] = a[on] * (1 - dark) + np.array(GAP_COLOR, np.float32) * dark

    # The rubber on the sticks is coarse, most of all in the hollow
    for n in ("Joystick-Left-Ring", "Joystick-Right-Ring"):
        at = on_part[n]
        middle = (np.nanmin(at, (0, 1)) + np.nanmax(at, (0, 1))) / 2
        away = np.hypot(at[..., 0] - middle[0], at[..., 2] - middle[2])
        on = ~np.isnan(away)
        amount = np.where(away < 5.6, 0.30, 0.16)
        g = grain((SIZE, SIZE), 3.6, 11) * amount
        a[on] *= (1 + g[on])[:, None]

    # The touchpad: dark below the bend, with its dots
    fine = 4
    box = (0, 346, 388, 644)
    at = places(outer_sheet(meshes["Screen"]), box, fine)
    x, z = at[..., 0], at[..., 2]
    with np.errstate(invalid="ignore"):
        t = np.clip((z - BEND[1]) / (BEND[0] - BEND[1]), 0, 1)
        t = t * t * (3 - 2 * t)
        ground = np.array(PAD, np.float32) * (1 - t[..., None]) + np.array(PAD_EDGE, np.float32) * t[..., None]
        j = np.clip(np.round(x / DOTS["dx"] + (DOTS["across"] - 1) / 2), 0, DOTS["across"] - 1)
        i = np.clip(np.round((DOTS["top"] - z) / DOTS["dz"]), 0, DOTS["down"] - 1)
        away = np.hypot(x - (j - (DOTS["across"] - 1) / 2) * DOTS["dx"], z - DOTS["top"] + i * DOTS["dz"])
        dot = np.exp(-(away / DOTS["r"]) ** 2)[..., None]
    ground = ground * (1 - dot) + np.array(DOT, np.float32) * dot
    on = ~np.isnan(x)
    h, w = box[3] - box[1], box[2] - box[0]
    cover = on.reshape(h, fine, w, fine).mean((1, 3))[..., None]
    ground = np.where(on[..., None], ground, 0).reshape(h, fine, w, fine, 3).mean((1, 3)) / np.maximum(cover, 1e-6)
    reach = cover[..., 0] > 0
    a[box[1]:box[3], box[0]:box[2]][reach] = ground[reach]

    # The light bar on the back: brighter in the middle, as the strip is
    at = on_part["Triangle"]
    on = ~np.isnan(at[..., 0]) & (np.arange(SIZE)[:, None] > 1600)
    across = np.abs(at[on][:, 0]) / 21.9
    down = (at[on][:, 1] - 5.2) / 5.2
    green = 106 - 44 * np.minimum(across, 1.1) ** 2.3 - 16 * down ** 2
    blue = 250 - 7 * across ** 2 - 90 * np.clip(across - 1.05, 0, 1)
    lit = np.zeros((SIZE, SIZE, 3), np.float32)
    lit[on] = np.column_stack([np.ones(on.sum()), green, blue])
    a[on] = lit[on]

    return im, np.clip(carried(a, owner) + 0.5, 0, 255).astype(np.uint8)


def carried(picture, owner):
    """The picture with the space between the parts in the color of the
    nearest one. Where the shell and a button are equally near, the shell
    wins, because the rims of the buttons lie hidden in its holes."""
    def nearest(on):
        away, tag = cv2.distanceTransformWithLabels((~on).astype(np.uint8), cv2.DIST_L2, 5, labelType=cv2.DIST_LABEL_PIXEL)
        ys, xs = np.nonzero(on)
        first = np.zeros(tag.max() + 1, int)
        first[tag[ys, xs]] = np.arange(len(ys))
        k = first[tag]
        return away, ys[k], xs[k]

    shell = (owner == 2) | (owner == 3)
    (near, ys, xs), (other, yo, xo) = nearest(shell), nearest((owner > 0) & ~shell)
    wins = near < other + 0.5
    return picture[np.where(wins, ys, yo), np.where(wins, xs, xo)]


def outer_sheet(mesh):
    """The outermost of the three layers of the touchpad."""
    p, uv, n = mesh
    on = (uv[..., 0].max(1) < 384) & (uv[..., 1].min(1) > 345) & (uv[..., 1].max(1) < 642)
    return p[on], uv[on], n[on]


# ----------------------------------------------------------------------

def main():
    if len(sys.argv) < 2:
        raise SystemExit(__doc__)
    former, out = sys.argv[1], sys.argv[2] if len(sys.argv) > 2 else MODELS
    black = os.path.join(former, "JetBlack")

    # Decal.obj: the pieces that stay, and the four new plates
    p, uv, n = load(os.path.join(black, "Decal.obj"))
    piece = pieces(p)
    keep = np.ones(len(p), bool)
    label_mesh = None
    for k in np.unique(piece):
        on = piece == k
        corner = np.floor(uv[on].reshape(-1, 2).min(0) + 0.5)
        if any(np.abs(corner - c).max() < 3 for c in OLD_PLATES.values()):
            keep[on] = False
        elif corner[1] > 1660:
            label_mesh = (p[on], uv[on], n[on])
    groups = [(p[keep], uv[keep], n[keep])]
    for name, (part, axes, middle, size, box) in PLATES.items():
        groups.append(plate(os.path.join(black, part), axes, middle, size, box))
        print(f"  {name:8s} {size[0]:5.2f} x {size[1]:4.2f} mm  {len(groups[-1][0]):4d} triangles  on {part}")
    count = write_obj(os.path.join(out, "JetBlack", "Decal.obj"), "Decal", groups)
    print(f"  Decal.obj {len(p)} -> {count} triangles")

    x0, y0, x1, y1 = LABEL
    label_at = places(label_mesh, LABEL)
    ink = label(sony_letters(os.path.join(black, "Decal.png")))
    names = PARTS + ("MainBody", "MainBodyBack", "Screen", "Triangle", "Aux-Port", "Special")    # all that wear Body.jpg
    meshes = {m: load(os.path.join(black, m + ".obj")) for m in names}
    on_part = {m: places(mesh).astype(np.float32) for m, mesh in meshes.items()}
    owner = owners(on_part)
    for colorway, look in LOOK.items():
        a = paint_decal(os.path.join(former, colorway, "Decal.png"), look, label_at, ink)
        write_png(os.path.join(out, colorway, "Decal.png"), a)
        im, b = paint_body(os.path.join(former, colorway, "Body.jpg"), meshes, on_part, owner,
                           colorway == "MagmaRed")
        Image.fromarray(b, "RGB").save(os.path.join(out, colorway, "Body.jpg"), qtables=im.quantization,
                                       subsampling=0, progressive=True, optimize=True)
        for f in ("Decal.png", "Body.jpg"):
            print(f"  {colorway}/{f}: {os.path.getsize(os.path.join(former, colorway, f)):,} -> "
                  f"{os.path.getsize(os.path.join(out, colorway, f)):,} bytes")


if __name__ == "__main__":
    main()
