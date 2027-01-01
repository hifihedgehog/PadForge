"""Give the DualSense's signs, blacks, colors, clear covers and sticks the look of the real ones.

Usage:
    pip install numpy pillow
    python tools/dualsense_signs.py FORMER [COLORWAY ...]
    (FORMER is the folder PadForge.App/3DModels/DualSense as it was before)

The model has every sign in its right place, and showed several of them in
the wrong color. The places and colors here were measured in the maker's own
pictures of each controller (playstation.com, 2,880 pixels wide) and checked
in photos of real ones.

It rewrites the pictures of each colorway in place and moves nothing: every
part keeps its spot in Body.jpg, Decal.png and Transparent.png.

  Decal.png        the symbols, the arrows, the signs above create and
                   options, SONY and the letters on the shoulder buttons get
                   the tones of the real ones. The rubber ring of each stick
                   gets its pattern of small stars with three points, 35
                   around a turn, one point outward and two inward.
  Transparent.png  the covers over the keys are clear, the light around the
                   touchpad is deep blue, the strip below it is dark, and the
                   player light is a small white point. Midnight Black gets a
                   picture of its own, the others had one.
  Body.jpg         the middle, the grips, the sticks and the shoulder buttons
                   are black with a slight cool tone, the same on every
                   colorway. The shell, the touchpad, the keys and the two
                   small buttons get the colors of the real ones, and the
                   patterns of the two limited editions get their inks.
  Touchpad.obj     of Cobalt Blue, which Sterling Silver and Volcanic Red
                   share, becomes as wide as on the others.
"""
import io
import os
import sys

import numpy as np
from PIL import Image, ImageDraw, JpegImagePlugin

HERE = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
MODELS = os.path.join(HERE, "PadForge.App", "3DModels", "DualSense")

# Colorways that use another one's meshes.
MESHES = {"GrayCamo": "CosmicRed", "NovaPink": "CosmicRed",
          "DeepEarthSterling": "DeepEarthCobalt", "DeepEarthVolcanic": "DeepEarthCobalt"}

# Where the signs lie in Decal.png: left, top, right, bottom of 2,048.
SYMBOLS = ((345, 1389, 652, 1656), (1710, 1358, 1970, 1618), (1002, 1678, 1317, 1993), (1477, 1710, 1733, 1966))
ARROWS = ((34, 1112, 124, 1170), (1694, 1210, 1784, 1267), (34, 1975, 124, 2032), (821, 1976, 911, 2033))
SMALL = ((1824, 1788, 1981, 2023),)                     # above create and options
MAKER = ((880, 1020, 1940, 1093), (1024, 1214, 1604, 1322), (1052, 1483, 1555, 1578))
LETTERS = ((995, 801, 1863, 917),)                      # L2, R2, L1, R1
TITLE = ((900, 30, 2020, 215),)                         # the game's name on the back of Final Fantasy XVI
RINGS = ((497.25, 554.0), (497.25, 1550.7))             # the middle of each stick's ring

# The stars on a ring: how many a turn, the first row's distance from the
# stick's middle, the step from row to row, the height, the width of an arm
# at its root and at its tip, and the width of its slope, in millimeters.
STARS = dict(count=35, first=5.39, step=0.50, high=0.085, wide=0.155, tip=0.06, slope=0.10)

# The colors in the maker's pictures: the symbols on the keys, the arrows
# where they differ, the signs above create and options, SONY on the back, and
# the parts of the shell that change. "cross" is the four arrow keys where
# they differ from the other four. A sign on a light key is darker here than
# there, since the program's light is stronger. "covers" is the clear plastic
# over the keys: what it lays over a key's face and over its side. "dim" makes
# a part with a pattern of many tones darker by one factor, and "inks" gives
# each color of a pattern on black, as it was, its new color. "cool" says how
# much lighter the middle and the grips are beside black covers.
CLEAR = dict(face=(255, 255, 255, 5))
LOOKS = {
    "White": dict(ink=(138, 141, 150), small=(140, 153, 161), maker=(140, 153, 161),
                  covers=dict(face=(255, 255, 255, 8), side=(190, 190, 190, 41))),
    "Midnight": dict(ink=(108, 109, 113), small=(107, 113, 124), maker=(60, 62, 66), cool=1.3,
                     parts=dict(shell=(43, 44, 48), back=(34, 35, 37), pad=(39, 40, 44), keys=(25, 25, 26), button=(40, 42, 46)),
                     covers=dict(CLEAR, side=(14, 14, 15, 110))),
    "GrayCamo": dict(ink=(108, 109, 113), small=(196, 203, 210), maker=(50, 52, 59), dim=0.79,
                     parts=dict(back=(88, 91, 97), keys=(25, 25, 26), button=(40, 42, 46)),
                     covers=dict(CLEAR, side=(14, 14, 15, 110))),
    "NovaPink": dict(ink=(255, 134, 206), small=(252, 184, 233), maker=(215, 146, 184),
                     parts=dict(shell=(236, 66, 158), back=(221, 53, 143), pad=(234, 63, 155), keys=(225, 65, 148), button=(236, 66, 157)),
                     covers=dict(CLEAR, side=(172, 38, 108, 90))),
    "CosmicRed": dict(ink=(246, 91, 143), small=(249, 140, 184), maker=(178, 78, 114),
                      parts=dict(shell=(170, 32, 83), back=(157, 22, 63), pad=(170, 29, 80), keys=(171, 8, 71), button=(177, 31, 84)),
                      covers=dict(CLEAR, side=(104, 4, 40, 100))),
    "DeepEarthCobalt": dict(ink=(191, 206, 237), small=(165, 186, 227), maker=(112, 118, 190),
                            parts=dict(shell=(50, 56, 188), back=(30, 26, 128), pad=(52, 57, 187), keys=(10, 42, 150), button=(24, 23, 155)),
                            covers=dict(CLEAR, side=(0, 14, 84, 110))),
    "DeepEarthSterling": dict(ink=(216, 223, 240), small=(219, 224, 240), maker=(190, 196, 212),
                              parts=dict(shell=(164, 173, 191), back=(126, 138, 158), pad=(161, 172, 191), keys=(143, 150, 171), button=(134, 145, 164)),
                              covers=dict(CLEAR, side=(98, 105, 127, 80))),
    "DeepEarthVolcanic": dict(ink=(253, 183, 186), small=(253, 206, 209), maker=(150, 90, 93),
                              parts=dict(shell=(190, 28, 60), back=(114, 1, 11), pad=(183, 20, 51), keys=(166, 20, 46), button=(132, 2, 26)),
                              covers=dict(CLEAR, side=(88, 3, 16, 110))),
    "FFXVI": dict(ink=(108, 109, 113), small=(107, 113, 124), maker=(60, 62, 66), title=(218, 222, 234), cool=1.3,
                  parts=dict(shell=(43, 44, 48), back=(34, 35, 37), pad=(39, 40, 44), keys=(25, 25, 26), button=(40, 42, 46)),
                  inks=(((246, 229, 206), (186, 136, 112)), ((200, 238, 246), (120, 172, 200))),
                  covers=dict(CLEAR, side=(14, 14, 15, 110))),
    "SpiderMan2": dict(ink=(112, 117, 127), arrows=(108, 109, 113), small=(225, 227, 230), maker=(60, 62, 66), cool=1.3,
                       parts=dict(shell=(43, 44, 48), back=(34, 35, 37), pad=(39, 40, 44), keys=(218, 221, 232),
                                  cross=(25, 25, 26), button=(40, 42, 46)),
                       inks=(((255, 49, 75), (194, 38, 54)), ((255, 255, 255), (224, 225, 226))),
                       covers=dict(CLEAR, side=(190, 190, 190, 41), cross=(14, 14, 15, 110))),
}
RING = (46, 49, 54)             # the rubber of the sticks
LETTER = (19, 20, 23)           # L1, R1, L2 and R2, darker than their buttons
BLACK = (0.945, 0.995, 1.095)   # the tone of the real black: a little cool
COOL = (0.87, 1.01, 1.19)       # and beside neutral black covers, where it also is lighter
MIDDLE = 36.5                   # how light the middle is, and what else is black
DARK = {"L1": 43.5, "R1": 43.5, "Shoulder-Left-Trigger": 44.5, "Shoulder-Right-Trigger": 44.5,
        "Joystick-Left-Ring": 46.5, "Joystick-Right-Ring": 46.5,
        "LeftStickClick": 35.5, "RightStickClick": 35.5, "Special": 26.5}
PORT = 49                       # the socket of the cable
GROUND = 52                     # the former black below the patterns
BAR = (12, 66, 232)             # the light around the touchpad
STRIP = (40, 43, 48)            # what does not shine of it
MUTE = (80, 83, 88)             # the mute button


def obj(name, former, part):
    """A mesh of a colorway: points, picture places, normals, triangles."""
    path = os.path.join(former, name, part)
    if not os.path.exists(path):
        path = os.path.join(former, MESHES[name], part)
    v, t, n, f = [], [], [], []
    with open(path, encoding="utf-8") as h:
        for line in h:
            p = line.split()
            if not p:
                continue
            if p[0] == "v":
                v.append([float(x) for x in p[1:4]])
            elif p[0] == "vt":
                t.append([float(x) for x in p[1:3]])
            elif p[0] == "vn":
                n.append([float(x) for x in p[1:4]])
            elif p[0] == "f":
                q = [[int(y) - 1 for y in x.split("/")] for x in p[1:]]
                f += [[q[0], q[i], q[i + 1]] for i in range(1, len(q) - 1)]
    return np.array(v), np.array(t), np.array(n), np.array(f)


def smooth(x, a, b):
    x = np.clip((x - a) / (b - a), 0, 1)
    return x * x * (3 - 2 * x)


def tinted(a, boxes, rgb):
    """The signs inside the boxes in one color. Their edges stay soft."""
    for x0, y0, x1, y1 in boxes:
        q = a[y0:y1, x0:x1]
        q[q[..., 3] > 0, :3] = rgb


def starred(a, former, name, rgb):
    """The stars on the rings, as light from above shows them."""
    v, t, _, f = obj(name, former, "Decal-Joystick-Left-Ring.obj")
    q = f.reshape(-1, 3)
    p, u = v[q[:, 0]], t[q[:, 1]]
    mid = (v.min(0) + v.max(0)) / 2
    r = np.hypot(p[:, 0] - mid[0], p[:, 2] - mid[2])
    k = np.hypot(u[:, 0] * 2048 - RINGS[0][0], (1 - u[:, 1]) * 2048 - RINGS[0][1])
    rows = np.unique(np.c_[k, r, p[:, 1]].round(1), axis=0)
    rows = np.array([rows[np.abs(rows[:, 0] - c) < 4].mean(0) for c in np.unique((rows[:, 0] / 9).round()) * 9
                     if (np.abs(rows[:, 0] - c) < 4).any()])
    along = np.r_[0, np.cumsum(np.hypot(np.diff(rows[:, 1]), np.diff(rows[:, 2])))]

    more = 2                                            # finer than the picture, then halved
    n = 1000 * more
    y, x = np.mgrid[0:n, 0:n]
    x, y = (x + 0.5) / more - 500, 500 - (y + 0.5) / more
    far, turn = np.hypot(x, y), np.arctan2(y, x)
    s, rad = np.interp(far, rows[:, 0], along), np.interp(far, rows[:, 0], rows[:, 1])
    S, pitch = STARS, 2 * np.pi / STARS["count"]
    s0 = np.interp(S["first"], rows[:, 1], along)
    high = np.zeros((n, n), np.float32)
    on = (far > 205) & (far < 505)
    for i in range(int((along[-1] - s0) / S["step"]) + 3):
        at = on & (s > s0 + (i - 1.4) * S["step"]) & (s < s0 + (i + 1.7) * S["step"])
        px = (((turn[at] - np.pi / 2) / pitch - 0.5 * (i % 2) + 0.5) % 1.0 - 0.5) * pitch * rad[at]
        py = s[at] - s0 - i * S["step"]
        best = high[at]
        for ex, ey in ((0.0, 1.2), (0.43, -0.86), (-0.43, -0.86)):
            ax, ay = ex * pitch * rad[at], ey * S["step"]
            g = np.clip((px * ax + py * ay) / (ax * ax + ay * ay), 0, 1)
            d = np.hypot(px - g * ax, py - g * ay) - (S["wide"] * (1 - g) + S["tip"] * g)
            best = np.maximum(best, S["high"] * (1 - 0.6 * g) * smooth(-d, 0, S["slope"]))
        high[at] = best
    down, right = np.gradient(high)
    outward = (right * x - down * y) / np.maximum(far, 1) * more
    around = (-right * y - down * x) / np.maximum(far, 1) * more
    outward /= np.maximum(np.interp(far, (rows[1:, 0] + rows[:-1, 0]) / 2, np.diff(along) / np.diff(rows[:, 0])), 1e-3)
    around /= np.maximum(rad / np.maximum(far, 1), 1e-3)
    up = (outward * y + around * x) / np.maximum(far, 1)
    light = 1 + 0.34 * np.tanh(-1.5 * up) + 0.30 * (high / S["high"] - 0.42)
    light = light.reshape(n // more, more, n // more, more).mean((1, 3))
    light = 1 + np.round((light - 1) / 0.075) * 0.075      # few steps keep the file small
    for cx, cy in RINGS:
        x0, y0 = int(round(cx)) - 500, int(round(cy)) - 500
        left, top = max(0, -x0), max(0, -y0)
        q = a[y0 + top:y0 + 1000, x0 + left:x0 + 1000]
        l, d = (m[top:top + q.shape[0], left:left + q.shape[1]] for m in (light, far[::more, ::more]))
        m = (q[..., 3] > 0) & (d > 215)
        q[m, :3] = np.clip(np.array(rgb) * l[m][:, None] + 0.5, 0, 255).astype(np.uint8)


def drawn(former, name):
    return np.array(Image.open(os.path.join(former, name, "Decal.png")).convert("RGBA"))


def decal(former, name, look):
    a = drawn(former, name)
    if "parts" in look:                                 # the lines are a tenth of the square wide
        for giver, boxes in (("DeepEarthCobalt", SYMBOLS + ARROWS), ("White", SMALL)):
            b = drawn(former, giver)
            for x0, y0, x1, y1 in boxes:
                a[y0:y1, x0:x1] = b[y0:y1, x0:x1]
    starred(a, former, name, np.array(COOL) * 48 if "cool" in look else RING)
    tinted(a, SYMBOLS, look["ink"])
    tinted(a, ARROWS, look.get("arrows", look["ink"]))
    tinted(a, SMALL, look["small"])
    tinted(a, MAKER, look["maker"])
    tinted(a, LETTERS, LETTER)
    if "title" in look:
        tinted(a, TITLE, look["title"])
    return Image.fromarray(a, "RGBA")


def covers(v, f):
    """Which triangles of the clear part are the covers over the keys. The
    rest is the light around the touchpad."""
    x, z = v[f[..., 0]][..., 0], v[f[..., 0]][..., 2]
    return ((x.max(1) < -34.5) | ((x.min(1) > 34.5) & (z.max(1) < 40.2))
            | (np.hypot(x - 38.05, z - 22.3).max(1) < 5.75))


def filled(t, f, size, more=0):
    """The place of some triangles in a picture."""
    im = Image.new("L", (size, size), 0)
    d = ImageDraw.Draw(im)
    for q in t[f[..., 1]]:
        p = [(u * size - 0.5, (1 - w) * size - 0.5) for u, w in q]
        d.polygon(p, fill=255, outline=255)
        if more:
            d.line(p + p[:1], fill=255, width=more)
    return np.array(im) > 0


def clear(former, name, look):
    """The covers over the keys as clear as glass, and the light."""
    a, light = plain(former, name)
    v, t, _, f = obj(name, former, "Transparent.obj")
    p = v[f[..., 0]]
    k = np.cross(p[:, 1] - p[:, 0], p[:, 2] - p[:, 0])
    flat = k[:, 1] < -0.85 * np.linalg.norm(k, axis=1)
    on = covers(v, f)
    side, top = filled(t, f[on & ~flat], a.shape[0], 3), filled(t, f[on & flat], a.shape[0], 1)
    a[side] = look["covers"]["side"]
    if "cross" in look["covers"]:
        a[filled(t, f[on & ~flat & (p[..., 0].max(1) < 0)], a.shape[0], 3)] = look["covers"]["cross"]
    a[top] = look["covers"]["face"]
    bar = filled(t, f[~on], a.shape[0], 3) & ~side & ~top
    q = light[bar].astype(float)
    most, least = q.max(1), q.min(1)
    blue = smooth((most - least) / np.maximum(most, 1), 0.15, 0.75)[:, None]
    a[bar] = np.c_[np.array(STRIP) * (1 - blue) + np.array(BAR) * blue, np.full(len(q), 242)].round().astype(np.uint8)
    for q in f[~on & (np.abs(p[..., 0]).max(1) < 9) & (p[..., 2].max(1) < 20)]:
        lit(a, t[q[:, 1]], v[q[:, 0], 0])
    _, t, _, f = obj(name, former, "MuteButton.obj")
    a[filled(t, f, a.shape[0], 3)] = (*MUTE, 236)
    return Image.fromarray(a, "RGBA")


def plain(former, name):
    """An empty picture for the clear part, and the former one, which says
    where the light around the touchpad ends. Midnight Black had no picture
    of its own and showed its shell's."""
    path = os.path.join(former, name, "Transparent.png")
    if not os.path.exists(path):
        path = os.path.join(former, name, "Body.jpg")
    light = np.array(Image.open(path).convert("RGB"))
    return np.zeros((*light.shape[:2], 4), np.uint8), light


def lit(a, t, x):
    """The player light on one triangle of the strip: a small white point
    in the middle that fades to both sides."""
    size = a.shape[0]
    p = np.c_[t[:, 0], 1 - t[:, 1]] * size - 0.5
    lo, hi = np.floor(p.min(0)).astype(int), np.ceil(p.max(0)).astype(int) + 1
    lo, hi = np.maximum(lo, 0), np.minimum(hi, size)
    v, u = np.mgrid[lo[1]:hi[1], lo[0]:hi[0]]
    m = np.c_[p, np.ones(3)]
    if abs(np.linalg.det(m)) < 1e-6:
        return
    w = np.stack([u, v, np.ones_like(u)], -1) @ np.linalg.inv(m)
    on = w.min(2) > -0.02
    far = (w @ x)[on]
    glow = np.clip(np.exp(-(far / 1.25) ** 2) + 0.16 * np.exp(-(far / 2.8) ** 2), 0, 1)[:, None]
    q = a[lo[1]:hi[1], lo[0]:hi[0]]
    q[on, :3] = (np.array(STRIP) * (1 - glow) + 255 * glow).round().astype(np.uint8)


def shells(v, f):
    """The triangles of each closed shell in a mesh, the largest first."""
    _, same = np.unique(v.round(3), axis=0, return_inverse=True)
    g = same.reshape(-1)[f[..., 0]]
    label = np.arange(g.max() + 1)
    while True:
        low = label[g].min(1)
        new = label.copy()
        for k in range(3):
            np.minimum.at(new, g[:, k], low)
        new = new[new]
        if (new == label).all():
            break
        label = new
    p = v[f[..., 0]]
    area = np.linalg.norm(np.cross(p[:, 1] - p[:, 0], p[:, 2] - p[:, 0]), axis=1)
    label = label[g[:, 0]]
    size = np.bincount(label, area)
    return [label == i for i in np.argsort(-size)[:4]]


def lightness(a):
    return a @ np.array([0.299, 0.587, 0.114])


def facing(v, f, way):
    """The triangles that face the reader (way -1) or the other side (1)."""
    p = v[f[..., 0]]
    k = np.cross(p[:, 1] - p[:, 0], p[:, 2] - p[:, 0])
    return way * k[:, 1] > 0.7 * np.linalg.norm(k, axis=1)


def printed(old, inks):
    """How much of a pattern's color each place has, and the new color of it."""
    strength, ink, miss = np.zeros(len(old)), np.zeros((len(old), 3)), np.full(len(old), np.inf)
    for was, now in inks:
        d = np.array(was, float) - GROUND
        k = np.clip((old - GROUND) @ d / (d @ d), 0, 1)
        off = np.linalg.norm(old - GROUND - k[:, None] * d, axis=1)
        nearer = off < miss
        strength[nearer], ink[nearer], miss[nearer] = k[nearer], now, off[nearer]
    return strength[:, None], ink


def body(former, name, look):
    """The shell in the colors of the real one. What is black goes to one
    black, and a part with a color of its own keeps its light and dark."""
    im = Image.open(os.path.join(former, name, "Body.jpg"))
    old = np.asarray(im.convert("RGB")).astype(float)
    light, size = lightness(old), old.shape[0]
    v, t, _, f = obj(name, former, "MainBody.obj")
    back, middle, left, right = shells(v, f)
    tone = np.array(COOL if "cool" in look else BLACK)
    gain = MIDDLE * look.get("cool", 1) / np.median(light[filled(t, f[middle & facing(v, f, -1)], size)])
    w = (1 - smooth(old.max(2), 84, 128))[..., None]
    new = old * (1 - w) + (light * gain)[..., None] * tone * w

    def paint(m, front, color, base=None):
        """A part in one color, as light and dark as it was."""
        on = filled(m[1], m[3], size, 3)
        base = base or np.median(light[filled(m[1], m[3][front], size)])
        new[on] = np.array(color) * np.clip(light[on] / base, 0, 1.25)[:, None]

    if "parts" in look:
        for part, how in DARK.items():
            m = obj(name, former, part + ".obj")
            paint(m, np.ones(len(m[3]), bool), tone * how)
        p = v[f[..., 0]]
        socket = f[~(back | middle | left | right) & (np.abs(p[..., 0]).max(1) < 4.4) & (p[..., 2].min(1) > 44.3)
                   & (p[..., 1].min(1) > -10.8) & (p[..., 1].max(1) < -7.4)]
        paint((v, t, None, socket), np.ones(len(socket), bool), tone * PORT)
    files = {"pad": ("Touchpad",), "button": ("Back", "Start"), "keys": ("B1", "B2", "B3", "B4"),
             "cross": ("DPadUp", "DPadDown", "DPadLeft", "DPadRight")}
    parts = dict(look.get("parts", {}))
    if parts:
        parts.setdefault("cross", parts["keys"])
    for part, color in parts.items():
        for m in [obj(name, former, file + ".obj") for file in files.get(part, ())] or [
                (v, t, None, f[back if part == "back" else left | right])]:
            front = facing(m[0], m[3], 1 if part == "back" else -1)
            if "inks" not in look or part not in ("shell", "pad"):
                paint(m, front, color)
                continue
            on = filled(m[1], m[3], size, 3)
            k, ink = printed(old[on], look["inks"])
            new[on] = np.array(color) * np.clip(light[on] / GROUND, 0, 1)[:, None] * (1 - k) + ink * k
    if "dim" in look:
        for m in ((v, t, None, f[left | right]), obj(name, former, "Touchpad.obj")):
            on = filled(m[1], m[3], size, 3)
            new[on] = old[on] * look["dim"]
    return Image.fromarray(np.clip(new + 0.5, 0, 255).astype(np.uint8)), im


def touchpad(former):
    """The touchpad of the Deep Earth ones, 1.5 mm wider, as on the others.
    The light beside it showed too wide."""
    near, wide = (obj(name, former, "Touchpad.obj")[0][:, 0].max() for name in ("DeepEarthCobalt", "White"))
    with open(os.path.join(former, "DeepEarthCobalt", "Touchpad.obj"), encoding="utf-8") as h:
        lines = h.read().split("\n")
    for i, line in enumerate(lines):
        if line.startswith("v "):
            x, y, z = (float(n) for n in line.split()[1:])
            lines[i] = f"v {x * wide / near:.4f} {y:.4f} {z:.4f}"
    with open(os.path.join(MODELS, "DeepEarthCobalt", "Touchpad.obj"), "w", encoding="utf-8", newline="\r\n") as h:
        h.write("\n".join(lines))


def save(name, file, im, like=None):
    b = io.BytesIO()
    if like is not None:                                # with the tables of the picture it came from
        im.save(b, "JPEG", qtables=like.quantization, subsampling=JpegImagePlugin.get_sampling(like),
                progressive=True, optimize=True)
    else:
        im.save(b, "PNG", optimize=True)
    path = os.path.join(MODELS, name, file)
    before = os.path.getsize(path) if os.path.exists(path) else 0
    with open(path, "wb") as h:
        h.write(b.getvalue())
    print(f"  {name}/{file}  {before:,} -> {len(b.getvalue()):,} bytes")


def main():
    if len(sys.argv) < 2:
        sys.exit(__doc__)
    former = sys.argv[1]
    for name in sys.argv[2:] or LOOKS:
        look = LOOKS[name]
        save(name, "Decal.png", decal(former, name, look))
        save(name, "Transparent.png", clear(former, name, look))
        save(name, "Body.jpg", *body(former, name, look))
        if name == "DeepEarthCobalt":
            touchpad(former)


if __name__ == "__main__":
    main()
