"""Give the Xbox Series colorways the colors of the real controllers.

Usage:
    pip install numpy pillow
    python tools/xbox_series_signs.py FORMER
    (FORMER is a folder with the former PadForge.App/3DModels/XboxSeries)

The model came with the letters X, Y, A and B in cyan, lemon, pale green and
pale red, with signs on View, Menu and Share that could hardly be seen on
black, with a word XBOX in the shell's own color, and with shells that were
too pale or of another hue. The numbers below were measured in Microsoft's own
pictures of each colorway and in photos.

Places. The signs are not looked for by their color. The letters are parts of
the buttons' meshes, so a mesh says where its letter lies in the picture. The
printed signs lie at the same place in every colorway's Decal.png. The layout
of the pictures does not move, since the custom shells are laid on it.

Colors. The pictures hold the plain colors and soft shadows in the gaps. A
place keeps its shadows: the tool reads how dark each point is against the
old color and gives the new color the same share. The numbers are chosen for
the way the program shows them. The controller page shows a shell at about
0.9 times its color. A letter lies below a clear cover that takes a fifth of
its color away and adds some gray.

Prints of many colors have a list of what each color became, and a point
between two colors follows both.

A picture is always made from the former one, with the former tables for the
JPEG files, so untouched places stay as they were and every run writes the
same bytes.
"""
import functools
import os
import sys

import numpy as np
from PIL import Image, ImageDraw, ImageFilter, JpegImagePlugin

PROJ_ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
MODELS = os.path.join(PROJ_ROOT, "PadForge.App", "3DModels", "XboxSeries")
SIZE = 2048
BLEED = 3                   # how far a color reaches past its part, in points of the picture

# The colorways that borrow these meshes, as ControllerModelBase.SharedGeometry has it.
SHARED = {
    "Robot": "Carbon", "PulseRed": "Carbon", "DeepPink": "ElectricVolt",
    "ShockBlue": "ElectricVolt", "VelocityGreen": "ElectricVolt",
    "Porsche75th": "ElectricVolt", "DaystrikeCamo": "ElectricVolt",
}

# The letters A, B, X and Y: the mesh each one stands on.
LETTERS = {"A": "B1", "B": "B2", "X": "B3", "Y": "B4"}

# The colors of the letters: the old one and the new one. A channel of the old
# color above 255 was cut off in the picture, and its shadows show how high it
# really was.
CLASSIC = {
    "A": ((136, 248, 112), (110, 206, 53)),
    "B": ((276, 71, 69), (253, 38, 36)),
    "X": ((1, 206, 295), (0, 142, 228)),
    "Y": ((285, 267, 25), (246, 222, 0)),
}


def one(old, new):
    """The same color for all four letters."""
    return {k: (old, new) for k in LETTERS}


INK = {
    "Carbon": CLASSIC, "Robot": CLASSIC, "Porsche75th": CLASSIC,
    "ElectricVolt": one((248, 290, 1), (222, 246, 58)),
    "ShockBlue": one((66, 130, 277), (16, 74, 200)),
    "DeepPink": one((300, 104, 175), (255, 56, 118)),
    "VelocityGreen": one((88, 275, 116), (0, 200, 68)),
    "StellarShift": one((174, 118, 219), (126, 48, 188)),
    "DaystrikeCamo": one((79, 61, 57), (38, 22, 24)),
    "Remix": one((49, 49, 49), (28, 28, 29)),
}

# The faces and walls of the buttons on three colorways, which are darker than
# the sticks: the four with letters, then View, Menu and Share.
FOUR, THREE = ("B1", "B2", "B3", "B4"), ("Back", "Start", "Share")
CAPS = {
    "Remix": {FOUR: ((146, 146, 146), (98, 99, 99)), THREE: ((120, 120, 120), (92, 93, 93))},
    "StellarShift": {FOUR: ((85, 98, 126), (34, 36, 50)), THREE: ((87, 101, 130), (50, 55, 72))},
    "DaystrikeCamo": {FOUR: ((217, 63, 71), (142, 20, 28))},
}

# The colors of the shell, the sticks and what else is molded in the same
# plastic: the old one, cut off or not, and the new one.
SHELL = {
    "ElectricVolt": ((248, 290, 1), (214, 246, 8)),
    "ShockBlue": ((66, 130, 277), (44, 97, 200)),
    "VelocityGreen": ((88, 275, 116), (74, 212, 90)),
    "DeepPink": ((300, 104, 175), (242, 80, 134)),
}

# The shells with a print of many colors, which were too pale: each color as it
# was and as it is now. What is listed twice the same way was right and stays.
# Where white is listed, all grays stay.
WHITE = ((255, 255, 255), (255, 255, 255))
PRINTS = {
    "HaloInfinite": (
        ((137, 140, 145), (94, 97, 101)), ((69, 68, 73), (50, 51, 55)), ((42, 43, 45), (38, 39, 41)),
        ((29, 30, 32), (29, 30, 32)), ((248, 200, 92), (248, 200, 92)),
    ),
    "Remix": (
        ((127, 161, 126), (98, 131, 97)), ((75, 109, 118), (61, 90, 97)), ((171, 169, 154), (104, 104, 92)),
        ((190, 164, 137), (180, 172, 138)), ((230, 254, 116), (196, 220, 93)),
    ),
    "Porsche75th": (
        WHITE, ((255, 154, 32), (255, 98, 16)), ((104, 236, 132), (28, 202, 52)),
        ((30, 170, 255), (17, 128, 246)), ((251, 55, 60), (240, 33, 46)), ((255, 255, 111), (252, 217, 58)),
        ((78, 89, 107), (30, 36, 54)), ((40, 42, 47), (40, 42, 47)),
    ),
    "DaystrikeCamo": (
        ((218, 64, 72), (198, 55, 62)), ((255, 75, 87), (226, 72, 80)), ((147, 71, 61), (126, 60, 52)),
        ((66, 61, 57), (64, 60, 56)), ((117, 117, 127), (102, 101, 105)), ((35, 9, 10), (35, 9, 10)),
    ),
    "Starfield": (
        WHITE, ((255, 45, 72), (208, 54, 64)), ((255, 127, 70), (248, 108, 72)),
        ((255, 221, 124), (244, 186, 84)), ((62, 98, 156), (52, 76, 134)),
    ),
}
# The same for their sticks, triggers, bumpers and directional pads.
PARTS = {
    "Remix": (((229, 253, 116), (196, 220, 93)), ((120, 120, 120), (105, 105, 105))),
    "DaystrikeCamo": (((217, 63, 71), (160, 40, 47)), ((35, 9, 10), (35, 9, 10))),
    "Starfield": (
        WHITE, ((255, 251, 195), (240, 220, 182)), ((230, 203, 159), (214, 186, 150)),
        ((227, 48, 44), (172, 40, 47)),
    ),
}
# Stellar Shift runs from blue to purple. Each new channel is a sum of the old
# red, green and blue, which keeps its run smooth.
BLEND = ((0.83, -0.10, -0.39), (0.53, 1.27, 0.51), (-0.35, -0.21, 0.77))
# How much of each channel the bands around the sticks keep. Starfield's stick
# caps keep as much: they are gray on the real one and were white.
STICKS = {"Starfield": (0.80, 0.80, 0.80), "Remix": (0.875, 0.875, 0.875), "DaystrikeCamo": (0.74, 0.63, 0.66)}
# The two stripes of pale lilac on Porsche, which were nearly white and faded
# out: the color, and the corners of each stripe in Body.jpg. Other pieces of the
# shell that lie in a stripe's way there stay white.
LILAC = (253, 211, 244)
STRIPES = (((412, 1126), (466, 1115), (496, 1720), (432, 1720)), ((996, 1116), (1050, 1127), (1030, 1720), (966, 1720)))

# The places in Decal.png: left, top, right, bottom.
VIEW, MENU, SHARE = (1614, 28, 1841, 255), (1335, 1160, 1563, 1388), (1257, 25, 1584, 179)
EMBLEM = (838, 389, 1309, 860)
DOTS = (1438, 412, 1845, 816)
BANDS = (0, 1512, 2048, 2048)
# What is pressed into the plastic: the ball and the word XBOX and the sign on
# the battery's cover, and the waves beside the connect button.
PRESSED = ((60, 1050, 1260, 1511), (1, 891, 230, 1049), (270, 891, 470, 1049))

# Holes, as boxes in space in the model's millimeters: the steel in the USB
# port and the slot below the battery's cover. Both are dark on the real ones.
# The colorways' meshes differ by a few millimeters, and the boxes fit all.
HOLES = (((-4.3, -14.7, 40.8), (4.3, -9.7, 47.35)), ((-4.3, -6.5, -11.4), (4.3, -1.7, -5.9)))

# The signs of View, Menu and Share.
SMALL = {
    "Carbon": ((88, 90, 92), (153, 156, 158)),
    "HaloInfinite": ((105, 85, 38), (186, 158, 72)),
    "StellarShift": ((174, 118, 219), (138, 64, 192)),
    "Remix": ((58, 58, 58), (30, 30, 31)),
    "DaystrikeCamo": ((56, 56, 56), (44, 18, 20)),
}

# The four dots between the letters: yellow above, blue, red and green.
DOT = {"up": (252, 214, 12), "left": (4, 134, 232), "right": (236, 16, 28), "down": (112, 204, 52)}
DOTTED = {
    "ElectricVolt": dict(DOT, up=(255, 190, 0)), "ShockBlue": DOT, "PulseRed": DOT,
    "DeepPink": DOT, "VelocityGreen": dict(DOT, down=(12, 176, 66)),
}


# ----------------------------------------------------------------------
#  Places
# ----------------------------------------------------------------------

def mesh(folder, look, part):
    """The file a colorway takes a part's mesh from: its own or the one it shares."""
    name = os.path.join(folder, look, part + ".obj")
    return name if os.path.exists(name) else os.path.join(folder, SHARED[look], part + ".obj")


def corners(name):
    """A mesh's triangles: their corners in space and in the picture."""
    v, vt, at, on = [], [], [], []
    with open(name, encoding="utf-8") as fh:
        for line in fh:
            if line.startswith("v "):
                v.append([float(x) for x in line.split()[1:4]])
            elif line.startswith("vt "):
                vt.append([float(x) for x in line.split()[1:3]])
            elif line.startswith("f "):
                c = [t.split("/") for t in line.split()[1:]]
                for i in range(1, len(c) - 1):
                    tri = (c[0], c[i], c[i + 1])
                    at.append([int(t[0]) - 1 for t in tri])
                    on.append([int(t[1]) - 1 for t in tri])
    vt = np.array(vt) * (1, -1) + (0, 1)
    return np.array(v)[np.array(at)], vt[np.array(on)] * SIZE


def islands(uv):
    """Which connected piece of the picture each triangle belongs to."""
    root = {}

    def find(c):
        while root[c] != c:
            root[c] = root[root[c]]
            c = root[c]
        return c

    rows = [[tuple(c) for c in t] for t in uv.round(3)]
    for t in rows:
        for c in t:
            root.setdefault(c, c)
        for c in t[1:]:
            root[find(c)] = find(t[0])
    names = {}
    return np.array([names.setdefault(find(t[0]), len(names)) for t in rows])


def covered(uv):
    """The points of the picture that some triangles cover."""
    area = Image.new("L", (SIZE, SIZE))
    draw = ImageDraw.Draw(area)
    for t in uv:
        draw.polygon([tuple(c) for c in t], fill=255, outline=255)
    return np.asarray(area) > 0


def grown(area, by):
    return np.asarray(Image.fromarray(area.astype(np.uint8)).filter(ImageFilter.MaxFilter(2 * by + 1))) > 0


@functools.lru_cache(None)
def others(name):
    """The points of Body.jpg that the other parts of a colorway use. The
    motors' meshes do not count: they lie inside the shell."""
    folder, part = os.path.split(name)
    out = np.zeros((SIZE, SIZE), bool)
    for f in sorted(os.listdir(folder)):
        if f.endswith(".obj") and f != part and not f.startswith(("Decal", "Motor", "Transparent")):
            out |= covered(corners(os.path.join(folder, f))[1])
    return out


def place(name, uv, mine):
    """The points that some triangles of a part cover, with a rim around them
    as far as nothing else uses it."""
    own, rest = covered(uv[mine]), others(name) | covered(uv[~mine])
    return own & ~rest | grown(own, BLEED) & ~grown(rest, 2)


@functools.lru_cache(None)
def letter(name):
    """Where a button's letter and its cap lie in Body.jpg. The cap is a face
    and a wall, the two largest pieces, and the rest is the block of its
    letter."""
    v, uv = corners(name)
    piece = islands(uv)
    size = np.linalg.norm(np.cross(v[:, 1] - v[:, 0], v[:, 2] - v[:, 0]), axis=1)
    cap = np.isin(piece, np.argsort(np.bincount(piece, size))[-2:])
    return place(name, uv, ~cap), place(name, uv, cap)


def holes(name):
    """Where the pieces of the shell's mesh lie that belong to a hole as a
    whole."""
    v, uv = corners(name)
    piece = islands(uv)
    inside = np.zeros(len(piece), bool)
    for low, high in HOLES:
        outside = ((v < low) | (v > high)).any((1, 2))
        inside |= ~np.isin(piece, piece[outside])
    return place(name, uv, inside)


def box(corner):
    area = np.zeros((SIZE, SIZE), bool)
    x0, y0, x1, y1 = corner
    area[y0:y1, x0:x1] = True
    return area


# ----------------------------------------------------------------------
#  Colors
# ----------------------------------------------------------------------

def share(a, old):
    """How much of the old color each point has: 1 in the light, less in the
    shadows. Read from the channels that were not cut off, unless the point
    is one where all of them are."""
    old = np.array(old, float)
    use = (old <= 250) & (old > 40)
    if not use.any():
        use = old == old.max()
        s = a[..., use].sum(-1) / old[use].sum()
        return np.where(a[..., use].min(-1) >= 252, 1.0, s)
    return a[..., use].sum(-1) / old[use].sum()


def soft(t):
    t = np.clip(t, 0, 1)
    return t * t * (3 - 2 * t)


def calm(s):
    """The shadows without the grain of the JPEG file. Each point becomes the
    mean of those of its neighbors that are nearly as dark as it is."""
    total, count = np.zeros_like(s), np.zeros_like(s)
    for dy in range(-2, 3):
        for dx in range(-2, 3):
            t = np.roll(s, (dy, dx), (0, 1))
            near = np.abs(t - s) < 0.06
            total += np.where(near, t, 0)
            count += near
    return total / count


def recolored(a, old, new, area=None, even=calm):
    """The picture with one color changed for another, shadows kept. Without
    an area it is changed wherever the old one lies, by its hue."""
    s = share(a, old)
    if area is not None:
        return np.where(area[..., None], np.minimum(s, 1)[..., None] * np.array(new, float), a)
    seen = np.minimum(s[..., None] * np.array(old, float), 255)
    off = np.abs(a - seen).max(-1) / np.maximum(a.max(-1), 1)
    w = soft((0.34 - off) / 0.14) * soft((a.max(-1) / 255 - 0.10) / 0.08) * soft((1.25 - s) / 0.15)
    fresh = even(np.minimum(s, 1.1))[..., None] * np.array(new, float)
    return a + w[..., None] * (fresh - a)


def printed(a, colors):
    """The picture with a list of colors changed. A point follows the color it
    comes closest to, as light or as dark as it is, and one between two colors
    follows both. Grays stay where the list holds white."""
    out, total = np.zeros_like(a), np.zeros(a.shape[:2])
    for old, new in np.array(colors, float):
        s = np.clip((a @ old) / (old @ old), 0, 1.3)
        far = ((a - s[..., None] * old) ** 2).sum(-1) + (0.25 * (1 - s)) ** 2 * (old @ old)
        w = 1 / (far + 16) ** 2
        out += (w * s)[..., None] * new
        total += w
    out /= total[..., None]
    if WHITE in colors:
        out = a + soft((a.max(-1) - a.min(-1) - 8) / 16)[..., None] * (out - a)
    return out


def deeper(folder, look, a):
    """Body.jpg of a colorway whose print was too pale."""
    shell = mesh(folder, look, "MainBody")
    body, rest = covered(corners(shell)[1]), others(shell)
    on_shell = (body | grown(body, 4) & ~grown(rest, 2))[..., None]
    on_parts = (rest | grown(rest, 4) & ~grown(body, 2))[..., None] & ~on_shell
    first = np.stack([calm(a[..., i] / 255) * 255 for i in range(3)], -1)
    if look == "StellarShift":
        # Its grain is the paint's and stays for the most part.
        a = np.where(on_shell | on_parts, (0.6 * a + 0.4 * first) @ np.array(BLEND), a)
    if look in PRINTS:
        a = np.where(on_shell, printed(first, PRINTS[look]), a)
    if look in PARTS:
        a = np.where(on_parts, printed(first, PARTS[look]), a)
    if look == "Porsche75th":
        pale = soft((first.min(-1) - 232) / 8) * soft((np.minimum(first[..., 0], first[..., 2]) - first[..., 1] - 1) / 5)
        drawn, piece = Image.new("L", (SIZE, SIZE)), Image.new("I", (SIZE, SIZE))
        for stripe in STRIPES:
            ImageDraw.Draw(drawn).polygon(stripe, fill=255)
        uv = corners(shell)[1]
        for t, number in zip(uv, islands(uv)):
            ImageDraw.Draw(piece).polygon([tuple(c) for c in t], fill=int(number) + 1)
        front = grown(np.asarray(piece) == piece.getpixel((460, 1700)), 4)
        drawn = np.asarray(drawn.filter(ImageFilter.GaussianBlur(1))) / 255 * front * soft((first.min(-1) - 90) / 60)
        lilac = first.max(-1, keepdims=True) / 255 * np.array(LILAC)
        a = np.where(on_shell, a + np.maximum(pale, drawn)[..., None] * (lilac - a), a)
    if look == "Starfield":
        for part in ("Joystick-Left-Ring", "Joystick-Right-Ring"):
            name = mesh(folder, look, part)
            uv = corners(name)[1]
            stick = place(name, uv, np.ones(len(uv), bool)) & (first.max(-1) - first.min(-1) < 24)
            a = np.where(stick[..., None], a * np.array(STICKS[look]), a)
    for parts, (old, new) in CAPS.get(look, {}).items():
        for part in parts:
            name = mesh(folder, look, part)
            uv = corners(name)[1]
            cap = letter(name)[1] if parts is FOUR else place(name, uv, np.ones(len(uv), bool))
            a = np.where(cap[..., None], recolored(first, old, new, cap), a)
    return a


def pressed(a, alpha, corner):
    """A sign that is pressed into the plastic. It has the shell's color, only
    darker, a shadow below its upper edge and light on its lower one."""
    x0, y0, x1, y1 = corner
    cover = Image.fromarray(alpha[y0:y1, x0:x1].astype(np.uint8))
    at = np.asarray(cover.filter(ImageFilter.GaussianBlur(4))).astype(float) / 255
    plain = np.median(a[y0:y1, x0:x1][alpha[y0:y1, x0:x1] > 250], 0)
    edge = np.roll(at, 5, 0) - np.roll(at, -5, 0)
    tone = 0.45 + 0.41 * plain.mean() / 255 + 0.16 * edge
    a[y0:y1, x0:x1] = np.clip(tone, 0, 1)[..., None] * plain


def body(folder, look):
    """Body.jpg: the shell, the letters and the holes."""
    src = Image.open(os.path.join(folder, look, "Body.jpg"))
    first = np.asarray(src.convert("RGB")).astype(float)
    a = first
    if look in SHELL:
        a = recolored(a, *SHELL[look])
    if look in PRINTS or look == "StellarShift":
        a = deeper(folder, look, a)
    for name, (old, new) in INK.get(look, {}).items():
        ink = recolored(first, old, new, letter(mesh(folder, look, LETTERS[name]))[0])
        a = np.where((ink != first).any(-1, keepdims=True), ink, a)
    dark = holes(mesh(folder, look, "MainBody"))[..., None] & (a > 40)
    a = np.where(dark, 40 + 0.15 * (a - 40), a)
    Image.fromarray((a.clip(0, 255) + 0.5).astype(np.uint8)).save(
        os.path.join(MODELS, look, "Body.jpg"), qtables=src.quantization,
        subsampling=JpegImagePlugin.get_sampling(src), progressive=True, optimize=True)


def decal(folder, look):
    """Decal.png: the signs, the dots, the emblem and the bands around the
    sticks."""
    src = Image.open(os.path.join(folder, look, "Decal.png")).convert("RGBA")
    whole = np.asarray(src).astype(float)
    a = whole[..., :3].copy()
    signs = np.any([box(b) for b in (VIEW, MENU, SHARE, EMBLEM)], 0)[..., None]
    back = np.any([box(b) for b in PRESSED], 0)[..., None]
    if look == "StellarShift":
        a = np.where(signs, a, a @ np.array(BLEND))
    bands = box(BANDS)[..., None]
    if look in PRINTS:
        a = np.where(back, printed(a, PRINTS[look]), a)
        a = np.where(box(EMBLEM)[..., None], printed(a, PRINTS[look] + (WHITE,)), a)
    if look in PARTS:
        a = np.where(signs | back | bands, a, printed(a, PARTS[look]))
        a = np.where(bands, a * np.array(STICKS[look]), a)
    if look in SMALL:
        old, new = SMALL[look]
        for sign in (VIEW, MENU, SHARE):
            a = recolored(a, old, new, box(sign))
    if look in SHELL:
        a = np.where(bands, recolored(a, *SHELL[look], even=np.array), a)
    if look in DOTTED:
        x0, y0, x1, y1 = DOTS
        dx, dy = np.meshgrid(np.arange(SIZE) - (x0 + x1) / 2, np.arange(SIZE) - (y0 + y1) / 2)
        side = np.where(np.abs(dx) > np.abs(dy), np.where(dx < 0, "left", "right"), np.where(dy < 0, "up", "down"))
        for name, color in DOTTED[look].items():
            a[box(DOTS) & (side == name)] = color
    if look in ("Porsche75th", "StellarShift"):
        # White fields around a dark X, as on the black one. On these two they were the other way around.
        black = np.asarray(Image.open(os.path.join(folder, "Carbon", "Decal.png")).convert("RGBA")).astype(float)
        area = box(EMBLEM)
        whole = np.where(area[..., None], black, whole)
        a[area] = black[..., :3][area]
        if look == "StellarShift":
            dark = np.array((46.0, 46.0, 46.0))
            x = np.clip((255 - a) / (255 - dark), 0, 1).mean(-1, keepdims=True)
            a = np.where(area[..., None], 255 - x * (255 - np.array((58.0, 60.0, 76.0))), a)
    if look == "Starfield":
        # Its emblem is white on light gray.
        area = box(EMBLEM)[..., None]
        a = np.where(area, 255 - 0.46 * (255 - a), a)
    for sign in PRESSED:
        pressed(a, whole[..., 3], sign)
    # The former pictures hold even numbers alone, which packs well.
    even = np.where(a == np.asarray(src)[..., :3], a, np.round(a.clip(0, 255) / 2) * 2)
    out = np.concatenate([even, whole[..., 3:]], 2).clip(0, 255)
    Image.fromarray(out.astype(np.uint8)).save(os.path.join(MODELS, look, "Decal.png"), optimize=True)


def main():
    if len(sys.argv) != 2:
        raise SystemExit(__doc__)
    folder = sys.argv[1]
    for look in sorted(os.listdir(folder)):
        if os.path.exists(os.path.join(folder, look, "Body.jpg")):
            body(folder, look)
            decal(folder, look)
            sizes = [os.path.getsize(os.path.join(root, look, f)) for root in (folder, MODELS)
                     for f in ("Body.jpg", "Decal.png")]
            print(f"  {look:14s} Body.jpg {sizes[0]:8,} -> {sizes[2]:8,}   Decal.png {sizes[1]:8,} -> {sizes[3]:8,}")


if __name__ == "__main__":
    main()
