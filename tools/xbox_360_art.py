"""Draw the Xbox 360 Controller's 2D art from its own shapes.

Every outline of the picture is taken from the meshes of PadForge's 3D model
(3DModels/XBOX360) and painted in flat tones with the means of flat_art.py.
Nothing is traced from a photo. The first look is the white one of 2005.

Views. The shell and everything on its front are drawn straight on. From
there the bumpers and the piece between them show a sliver, and the triggers
nothing, so what lies behind the shell's upper edge is raised over it, and
the more the further back it lies. The triggers go by a measure of their
own. The shell's lower lip and the gray under side with the headset socket
are turned into view the same way, the other way around, and only between
the grips.

Signs. The letters on the buttons, the arrows, BACK, START, the digits
around the ring of light and the X are the model's. What the real one has on
its upper side is missing there, so LB, RB, LT, RT and the maker's name are
written in fonts that come with Windows, and the port, the connect button
and its waves are drawn here. The maker's name is read from above, so it
stands on its head.

Where the picture leaves the model it follows the real one. The arms of the
cross are wider, both sticks stand in holes of one size and are a darker
gray than the cross, and the triggers are white like the shell.

tools/overlay_positions.py imports this and writes Xbox360Layout from what
build() returns.
"""
import os
import sys

import numpy as np
from fontTools.pens.recordingPen import DecomposingRecordingPen
from fontTools.ttLib import TTFont
from scipy.ndimage import gaussian_filter1d
from scipy.sparse import coo_matrix
from scipy.sparse.csgraph import connected_components
from shapely import affinity
from shapely.geometry import LineString, Polygon, box
from shapely.ops import transform, unary_union

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import flat_art as art  # noqa: E402

MESHES = os.path.join(art.MODELS, "XBOX360")
FONTS = os.path.join(os.environ.get("WINDIR", "C:/Windows"), "Fonts")

SCALE = 10.0                    # canvas pixels per millimeter
MARGIN = 6                      # empty pixels around the picture

# What lies behind the shell's upper edge moves up by the first number for
# each millimeter it lies further back than the second.
RAISED, TRIGGER = (0.7, -11.0), (0.5, -20.0)
SLIT = -10.7                    # the slit between the shell and the piece behind it

# The under side moves down by LOW for each millimeter behind LOW_FRONT, with
# the shell's lower lip. That holds up to LOW_FROM millimeters from the middle
# and fades until LOW_TO.
LOW, LOW_FRONT, LOW_FROM, LOW_TO = 0.45, -9.7, 16.0, 48.0
LIP = 0.35                      # how far the outline lies below the lip's edge
UNDER = -32.55                  # how low the under side lies between the grips

# The sticks: the cap, the hollow in it and the four dots, then the hole, its
# rim and the foot of the cone around it.
LEFT_STICK, RIGHT_STICK = (-42.20, 21.436), (21.045, -3.559)
CAP_R, HOLLOW_R, DOT_AT, DOT_R = 9.49, 7.95, 7.2, 0.42
HOLE_R, RIM_R, FOOT_R = 10.35, 11.3, 15.6
NECK_R, BASE_R = 4.7, 9.4

# The d-pad: the disc, the hole, the flat rim around it and its foot.
DPAD, DPAD_R, DPAD_HOLE, DPAD_RIM, DPAD_FOOT = (-21.993, -3.559), 11.6, 12.13, 14.5, 15.8
ARM_WIDER = 1.5                 # on each side of an arm

GUIDE, BALL_R, RING_R = (0.0, 20.11), 7.18, 8.60
CAP, CAP_GAP = 5.10, 0.35       # a letter button and the gap around it

# The piece between the bumpers. What stands on it is placed by how far it
# is from the middle and how deep behind the front edge: the port, the tongue
# in it, the connect button, the waves beside that and the maker's name.
STRIP_DEPTH = 13.0              # from the front edge to the rear one
PORT, TONGUE = box(-10.1, 7.9, 10.1, 12.7), box(-7.6, 9.7, 7.6, 11.2)
CONNECT, CONNECT_R, WAVES = (-14.6, 9.65), 2.05, (-16.2, 9.65)
MAKER_DEPTH, MAKER_HEIGHT = 5.2, 2.3
LETTERS, LETTERS_HEIGHT = "arialbd.ttf", 2.1
BUMPER_SIGN, TRIGGER_SIGN = (41.7, 51.3), (41.9, 56.9)

# The headset socket on the gray under side: its plate, two slots and the
# jack. It lies so far back that only its front half showed, so it stands
# 1.2 mm further to the front here.
SOCKET, SLOT, JACK, JACK_R, JACK_HOLE = box(-8.8, -0.9, 8.8, 5), (4.75, 1.2, 1.9, 0.9), (0, 1.2), 1.75, 1.15

# The white one of 2005. The grays are the ones of the first colored
# controllers (Green, Pink and the two blue ones), whose gray parts are the
# same: the sticks are darker than the cross and the under side.
COLORS = {"shell": (228, 229, 226), "bumpers": (228, 229, 226), "triggers": (228, 229, 226), "small": (228, 229, 226),
          "middle": (110, 115, 113), "dpad": (112, 117, 114), "sticks": (92, 98, 96),
          "guide": (210, 211, 211), "mark": (111, 160, 44), "rings": (28, 29, 31), "lightstrip": (53, 208, 80),
          "signs": (161, 162, 159), "letterA": (168, 207, 80), "letterB": (255, 126, 92),
          "letterX": (112, 174, 242), "letterY": (255, 220, 90), "buttons": (94, 156, 8)}

# The letter buttons: the region of the letter and the real color of the
# floor under the clear cap.
FACES = {"B1": ("letterA", (94, 156, 8)), "B2": ("letterB", (220, 26, 10)),
         "B3": ("letterX", (17, 96, 204)), "B4": ("letterY", (247, 158, 8))}

SEAM, CREASE = -0.45, -0.20     # a line inside a part, and a soft one
LIT, SHADE, DEEP = 0.08, -0.07, -0.14
HOLE = (20, 21, 23)             # what lies in a hole or a gap
METAL = (58, 64, 67)            # the port's lining and its tongue


# ----------------------------------------------------------------------
#  Parts of a mesh
# ----------------------------------------------------------------------

def joined(names):
    """Several parts as one set of points and triangles, and which part each
    triangle is of."""
    points, faces, owner, k = [], [], [], 0
    for i, name in enumerate(names):
        p, f = art.mesh(MESHES, name)
        points.append(p)
        faces.append(f + k)
        owner.append(np.full(len(f), i))
        k += len(p)
    return np.concatenate(points), np.concatenate(faces), np.concatenate(owner)


def depth(points, faces, normal, seen, corner):
    """How deep the surface lies at each pixel, and where the pixels are."""
    t = np.where(seen >= 0, seen, 0)
    a, n = points[faces[t][..., 0]], normal[t]
    h, w = seen.shape
    x = (np.arange(w) + 0.5) / art.FINE + corner[0]
    z = (np.arange(h) + 0.5)[:, None] / art.FINE + corner[1]
    with np.errstate(all="ignore"):
        y = a[..., 1] - (n[..., 0] * (x - a[..., 0]) + n[..., 2] * (z - a[..., 2])) / n[..., 1]
    return np.where(seen >= 0, y, np.nan), x, z


def ring(x, y, r0, r1):
    return art.disc(x, y, r1).difference(art.disc(x, y, r0))


# ----------------------------------------------------------------------
#  Shapes
# ----------------------------------------------------------------------

def calmed(shape, fine, calm, share):
    """An outline that is the same on both sides, smoothed by `fine`
    millimeters, and by `calm` of them as far as `share` of a point says."""
    line = art.even(np.array(art.whole(shape).exterior.coords), 0.05)[:-1]
    a, b = (gaussian_filter1d(line, s / 0.05, axis=0, mode="wrap") for s in (fine, calm))
    w = np.clip(share(line[:, 0], line[:, 1]), 0, 1)[:, None]
    return art.whole(Polygon(a * (1 - w) + b * w))


def fade(x):
    """1 between the grips, and evenly down to 0 on them."""
    t = np.clip((LOW_TO - np.abs(x)) / (LOW_TO - LOW_FROM), 0, 1)
    return t * t * (3 - 2 * t)


def turned(p):
    """The points with the under side between the grips turned down, so that
    it shows from straight in front."""
    down = LOW * fade(p[:, 0]) * np.maximum(0, p[:, 1] - LOW_FRONT)
    return np.stack([p[:, 0], p[:, 1], p[:, 2] - down], 1)


def lowered(p):
    return art.straight(turned(p))


def rear(x, y, z):
    """Whether a point between the grips is one of the rear shell, which is
    the same part as the front one and is not drawn."""
    return (y > np.maximum(0, np.abs(x) - 30)) & (np.abs(x) < 46) & (z < -20)


def front(p):
    """As lowered(), with the rear shell out of the way."""
    flat = lowered(p)
    flat[rear(*p.T), 1] += 500
    return flat


def shell(openings):
    """The front shell, straight on, and the areas of it where the light from
    above falls in full, and where it falls little and least."""
    points, faces, owner = joined(["MainBody", "MotorLeft", "MotorRight", "MainBody-Charger"])
    near = points[faces][:, :, 0].min(1) < 1
    faces, owner = faces[near], owner[near]
    corner, size = np.array([-78.0, -62.0]), (int(79 * art.FINE), int(108 * art.FINE))
    view = turned(points)
    seen = art.nearest(art.straight(view), view[:, 1], faces, corner, size)
    y, x, z = depth(view, faces, art.normals(view, faces), seen, corner)
    face = (seen >= 0) & (owner[seen] < 3) & ~((y > SLIT) & (x > -55.6) & (z > 30))
    face &= ~rear(x, y, z)
    shape = art.solid(art.trace(face.astype(np.uint8), corner, art.FINE))
    # The two halves meet in a small peak at the middle of the upper edge and
    # of the lower one, which are even arcs on the real one.
    shape = calmed(shape, 0.8, 5.0, lambda x, z: (np.abs(z) > 25) * (22 - np.abs(x)) / 10)
    # The print of some designs goes down to the edge of the lower lip, so its
    # outline lies that much below it.
    shape = transform(lambda x, z: (x, z - LIP * (np.asarray(z) < -20) * fade(x)), shape)

    skin = face & ~art.stencil(openings, corner, size)
    n = art.facing(seen, art.normals(points, faces), skin, 1.6)
    light = 0.66 * n[..., 2] - 0.75 * n[..., 1]
    light[np.abs(n).sum(2) == 0] = 0.7

    def area(where):
        found = art.trace(where.astype(np.uint8), corner, art.FINE)
        found = [Polygon(p.exterior) for p in getattr(found, "geoms", [found]) if p.area > 20]
        return art.smooth(art.both(unary_union(found)).buffer(0.1), 2.0, corner=180)
    return shape, area(light > 0.90), area(light < 0.38), area(light < 0.17)


def under_side():
    """The gray lower part."""
    points, faces = art.mesh(MESHES, "MainBody-Charger")
    shape = art.solid(art.union(lowered(points), faces).buffer(3).buffer(-3))
    return calmed(shape, 1.2, 4.0, lambda x, z: (30 - np.abs(x)) / 12)


def on_under_side(shape):
    """A flat shape on the under side between the grips, seen from below:
    its height is the depth there."""
    def turn(x, y):
        x, y = np.atleast_1d(x), np.atleast_1d(y)
        flat = lowered(np.stack([x, y, np.full_like(x, UNDER)], 1))
        return flat[:, 0], flat[:, 1]
    return transform(turn, shape.segmentize(0.3))


def shoulder(names, rise, front, sigma=0.5, corner=38):
    """A bumper or a trigger in the raised view. It is carried down to where
    it stands from straight in front, so it goes in behind the shell."""
    points, faces, _ = joined(names)
    steps = [art.union(art.lifted(k, front)(points), faces) for k in np.linspace(0, rise, 12)]
    return art.solid(art.smooth(art.solid(unary_union(steps).buffer(0.3).buffer(-0.3)), sigma, corner))


def top_of(name, rise, front, outline):
    """The part of a raised shape that faces up."""
    points, faces = art.mesh(MESHES, name)
    flat = art.lifted(rise, front)(points)
    corner = flat.min(0) - 1
    size = tuple(np.ceil((flat.max(0) + 1 - corner) * art.FINE).astype(int))
    seen = art.nearest(flat, points[:, 1] - 2 * points[:, 2], faces, corner, size)
    n = art.facing(seen, art.normals(points, faces), seen >= 0, 0.25)
    top = art.solid(art.trace(((seen >= 0) & (n[..., 2] > 0.8)).astype(np.uint8), corner, art.FINE))
    return art.smooth(top, 0.5).intersection(outline)


def strip():
    """The piece between the bumpers: the lines of its front and its rear
    edge in the raised view, as functions of the distance from the middle."""
    points, faces = art.mesh(MESHES, "MainBody")
    n, t = art.normals(points, faces), points[faces]
    up = (n[:, 2] > 0.25) & (t[:, :, 2].min(1) > 33) & (t[:, :, 1].min(1) > SLIT) & (np.abs(t[:, :, 0]).max(1) < 31)
    own = faces[up]
    weld = np.unique(np.round(points, 2), axis=0, return_inverse=True)[1].reshape(-1)
    w = weld[own]
    a, b = w[:, [0, 1]].ravel(), w[:, [1, 2]].ravel()
    links = coo_matrix((np.ones(len(a)), (a, b)), shape=(weld.max() + 1,) * 2)
    piece = connected_components(links, directed=False)[1][w[:, 0]]
    first = np.abs(points[own].mean(1) - [0, -7, 37.1]).sum(1).argmin()
    shape = art.solid(art.union(art.lifted(*RAISED)(points), own[piece == piece[first]]))
    reach = shape.bounds[2]
    at = np.linspace(0, reach - 0.3, 60)
    low, high = np.array([shape.intersection(LineString([(x, 0), (x, 99)])).bounds[1::2] for x in at]).T

    def line(v):
        row = np.polynomial.Polynomial.fit(at ** 2, v, 7)

        def height(x):
            x = np.abs(np.asarray(x, float))
            on = np.minimum(x, reach)          # and straight on from its end
            return row(on ** 2) + 2 * on * row.deriv()(on ** 2) * (x - on)
        return height
    return reach, line(low), line(high)


def on_strip(shape, lines):
    """A flat shape laid on the strip. Its height is the depth there."""
    _, low, high = lines

    def bend(x, y):
        x, y = np.asarray(x), np.asarray(y)
        return x, low(x) + (high(x) - low(x)) * y / STRIP_DEPTH
    return transform(bend, shape.segmentize(0.5))


def word(text, font, height, slant=0.0):
    """A word as one shape, `height` being that of its capitals, with its
    middle at the point zero."""
    face = TTFont(os.path.join(FONTS, font))
    glyphs, names = face.getGlyphSet(), face.getBestCmap()
    shapes, x = [], 0.0
    for c in text:
        pen = DecomposingRecordingPen(glyphs)
        glyphs[names[ord(c)]].draw(pen)
        rings, line = [], []
        for act, p in pen.value:
            if act in ("moveTo", "lineTo"):
                line.append(p[0])
            elif act == "qCurveTo":
                off = list(p[:-1])
                on = [((off[i][0] + off[i + 1][0]) / 2, (off[i][1] + off[i + 1][1]) / 2) for i in range(len(off) - 1)] + [p[-1]]
                for q, e in zip(off, on):
                    s = line[-1]
                    line += [tuple((1 - t) ** 2 * s[k] + 2 * t * (1 - t) * q[k] + t * t * e[k] for k in (0, 1))
                             for t in np.linspace(0, 1, 9)[1:]]
            elif act == "closePath":
                rings.append(Polygon(line).buffer(0))
                line = []
        glyph = Polygon()
        for r in sorted(rings, key=lambda r: -r.area):
            glyph = glyph.symmetric_difference(r)
        shapes.append(affinity.translate(glyph, x, 0))
        x += glyphs[names[ord(c)]].width
    shape = affinity.skew(unary_union(shapes), slant, 0, origin=(0, 0))
    k = height / face["OS/2"].sCapHeight
    shape = affinity.scale(shape, k, k, origin=(0, 0))
    return affinity.translate(shape, -(shape.bounds[0] + shape.bounds[2]) / 2, -height / 2)


def maker(height):
    """The maker's name as it was written from 1987 to 2012: heavy and
    slanted, the first o cut open toward the s, and the s holding on to it."""
    name = affinity.scale(word("Microsoft", "ariblk.ttf", 1, 12), 0.858, 1, origin=(0, 0))
    name = name.difference(Polygon([(0.23, -0.243), (0.56, -0.115), (0.56, -0.243)]))
    name = name.union(Polygon([(0.38, -0.243), (0.774, -0.243), (0.774, -0.32), (0.6, -0.41), (0.38, -0.37)]))
    return affinity.scale(name, height, height, origin=(0, 0))


def cross():
    """The d-pad's raised cross. It is ARM_WIDER wider on each side than in
    the mesh, whose arms are too thin at the rim: 4.4 mm, and 7.4 mm on the
    real one."""
    points, faces, _ = joined(["DPadUp", "DPadDown", "DPadLeft", "DPadRight"])
    corner, size = np.array(DPAD) - 13, (26 * art.FINE, 26 * art.FINE)
    seen = art.nearest(art.straight(points), points[:, 1], faces, corner, size)
    y, x, z = depth(points, faces, art.normals(points, faces), seen, corner)
    r = np.hypot(x - DPAD[0], z - DPAD[1])
    # The cross is a shallow bowl, and the four fields between its arms lie
    # more than half a millimeter below it.
    bowl = -20.85 - 0.0172 * r ** 2
    high = (seen >= 0) & (np.nan_to_num(y) < bowl + 0.55)
    shape = art.solid(art.trace(high.astype(np.uint8), corner, art.FINE))
    return art.smooth(shape.buffer(ARM_WIDER), 0.3).intersection(art.disc(*DPAD, DPAD_R))


# ----------------------------------------------------------------------
#  The picture
# ----------------------------------------------------------------------

def well(sheet, x, y):
    """The cone around a stick and the hole in it."""
    tone = art.Tone
    sheet.paint(art.disc(x, y, FOOT_R + 0.13), tone("shell", CREASE))
    sheet.paint(art.disc(x, y, FOOT_R - 0.13), tone("shell"))
    shade = art.disc(x, y, FOOT_R - 0.13).difference(art.disc(x, y + 2.6, FOOT_R - 0.5))
    sheet.paint(shade, tone("shell", DEEP))
    sheet.paint(ring(x, y, HOLE_R, RIM_R), tone("shell", LIT))
    sheet.paint(ring(x, y, RIM_R - 0.08, RIM_R + 0.08), tone("shell", CREASE))
    sheet.part(art.disc(x, y, HOLE_R), HOLE, ink=tone("shell", art.INK_STEP))
    sheet.paint(art.disc(x, y - 0.2, BASE_R), tone("sticks", -0.45))
    sheet.paint(art.disc(x, y, NECK_R), tone("sticks", -0.62))


def stick(sheet, x, y):
    """A cap from above: its rim, the hollow and the four dots in it."""
    tone = art.Tone
    inside = sheet.part(art.disc(x, y, CAP_R), tone("sticks", LIT))
    sheet.paint(inside.difference(art.disc(x, y + 1.1, CAP_R - 0.35)), tone("sticks", -0.12))
    sheet.paint(art.disc(x, y, HOLLOW_R), tone("sticks", -0.16))
    sheet.paint(art.disc(x, y, HOLLOW_R).intersection(art.disc(x, y - 1.3, HOLLOW_R - 0.1)), tone("sticks", -0.06))
    for dx, dy in ((0, 1), (0, -1), (1, 0), (-1, 0)):
        sheet.paint(art.disc(x + dx * DOT_AT, y + dy * DOT_AT, DOT_R + 0.14), tone("sticks", -0.42))
        sheet.paint(art.disc(x + dx * DOT_AT, y + dy * DOT_AT + 0.05, DOT_R), tone("sticks", 0.20))


def build(out_dir):
    """Draw the base and every press picture, and return where each of them
    stands on the base."""
    tone = art.Tone
    button = {n: art.disc(*art.outline(MESHES, n).centroid.coords[0], CAP) for n in FACES}
    small = {n: art.outline(MESHES, n) for n in ("Back", "Start")}
    face, lit, shade, deep = shell(unary_union([
        art.disc(*LEFT_STICK, 16.8), art.disc(*RIGHT_STICK, 17.5), art.disc(*DPAD, 17.2),
        art.disc(*GUIDE, 9.6), *(s.buffer(1.4) for s in small.values()), *(s.buffer(1.2) for s in button.values())]))
    gray = under_side()
    lines = strip()
    reach, low_line, high_line = lines
    x = np.linspace(-reach - 1.5, reach + 1.5, 251)     # its ends lie under the bumpers
    connector = Polygon([*np.stack([x, low_line(x) - 4], 1), *np.stack([x, high_line(x)], 1)[::-1]])
    bumper = shoulder(["L1", "LeftShoulderBottom"], *RAISED)
    trigger = shoulder(["Shoulder-Left-Trigger"], *TRIGGER, sigma=1.1, corner=180)

    left, low, _, _ = unary_union([face, gray]).buffer(art.LINE / 2).bounds
    high = trigger.buffer(art.LINE / 2).bounds[3]
    half, above = (int(np.ceil(v * SCALE)) + MARGIN for v in (-left, high))
    height = above + int(np.ceil(-low * SCALE)) + MARGIN

    def sheet_of():
        return art.Sheet(2 * half, height, (half, above), SCALE, COLORS)

    sheet = sheet_of()
    # The gray under side.
    band = sheet.part(gray, tone("middle"))
    sheet.paint(band.difference(affinity.translate(band, 0, 1.3)), tone("middle", -0.18))

    # The piece between the bumpers, and the bumpers.
    inside = sheet.part(connector, tone("bumpers"))
    sheet.paint(on_strip(box(-reach, 0, reach, 2.6), lines).intersection(inside), tone("bumpers", LIT))
    inside = sheet.part(bumper, tone("bumpers", SHADE))
    sheet.paint(top_of("L1", *RAISED, inside), tone("bumpers", LIT))

    # The shell.
    inside = sheet.part(face, tone("shell"))
    sheet.paint(shade.intersection(inside), tone("shell", SHADE))
    sheet.paint(deep.intersection(inside), tone("shell", DEEP))
    sheet.paint(lit.intersection(inside), tone("shell", LIT))
    sheet.mirror()

    # The socket for the headset.
    plate = on_under_side(SOCKET.buffer(-1.4).buffer(1.4))
    sheet.paint(plate.buffer(art.THIN / 2).intersection(band), tone("middle", art.INK_STEP))
    sheet.paint(plate.buffer(-art.THIN / 2).intersection(band), tone("middle", -0.28))
    x, y, a, b = SLOT
    for side in (-1, 1):
        slot = box(side * x - a, y - b, side * x + a, y + b).buffer(-0.8).buffer(0.8)
        sheet.paint(on_under_side(slot), HOLE)
    sheet.paint(on_under_side(art.disc(*JACK, JACK_R)), tone("middle", 0.05))
    sheet.paint(on_under_side(art.disc(*JACK, JACK_HOLE)), HOLE)

    # What the strip carries.
    x0, y0, x1, y1 = PORT.bounds
    port = PORT.buffer(-1.3).buffer(1.3).union(box(x0, (y0 + y1) / 2, x1, y1))     # round corners in front
    sheet.part(on_strip(port, lines), METAL, ink=tone("bumpers", art.INK_STEP))
    sheet.paint(on_strip(port.buffer(-0.75), lines), HOLE)
    sheet.paint(on_strip(TONGUE, lines), METAL)
    sheet.part(on_strip(art.disc(*CONNECT, CONNECT_R), lines), tone("bumpers", LIT), art.THIN)
    x, y = WAVES
    for i in range(3):
        wave = ring(x, y, 2.1 + 0.9 * i, 2.45 + 0.9 * i).intersection(Polygon([(x, y), (x - 8, y + 4), (x - 8, y - 4)]))
        sheet.paint(on_strip(wave, lines), tone("bumpers", SEAM))
    name = affinity.translate(affinity.rotate(maker(MAKER_HEIGHT), 180, origin=(0, 0)), 0, MAKER_DEPTH)
    sheet.paint(on_strip(name, lines), tone("bumpers", SEAM))
    for name, side in (("LB", -1), ("RB", 1)):
        sign = word(name, LETTERS, LETTERS_HEIGHT)
        sheet.paint(affinity.translate(sign, side * BUMPER_SIGN[0], BUMPER_SIGN[1]), tone("bumpers", SEAM))

    # The wells of the sticks and of the d-pad.
    well(sheet, *LEFT_STICK)
    well(sheet, *RIGHT_STICK)
    sheet.paint(art.disc(*DPAD, DPAD_FOOT + 0.13), tone("shell", CREASE))
    sheet.paint(art.disc(*DPAD, DPAD_FOOT - 0.13), tone("shell", SHADE))
    shade = art.disc(*DPAD, DPAD_FOOT - 0.13).difference(art.disc(DPAD[0], DPAD[1] + 1.4, DPAD_FOOT - 0.4))
    sheet.paint(shade, tone("shell", DEEP))
    sheet.paint(art.disc(*DPAD, DPAD_RIM), tone("shell", LIT))
    sheet.paint(ring(*DPAD, DPAD_RIM - 0.08, DPAD_RIM + 0.08), tone("shell", CREASE))
    sheet.part(art.disc(*DPAD, DPAD_HOLE), HOLE, ink=tone("shell", art.INK_STEP))
    arms, disc = cross(), art.disc(*DPAD, DPAD_R)
    sheet.paint(disc, tone("dpad", -0.20))
    sheet.paint(arms.buffer(art.THIN / 2).intersection(disc), tone("dpad", SEAM))
    sheet.paint(arms.buffer(-art.THIN / 2), tone("dpad"))

    # The Xbox button and the ring of light.
    gx, gy = GUIDE
    sheet.part(art.disc(gx, gy, RING_R), tone("rings", -0.4), ink=tone("shell", art.INK_STEP))
    quarter = ring(gx, gy, BALL_R + 0.22, RING_R - 0.18)
    for sx, sy in ((-1, 1), (1, 1), (-1, -1), (1, -1)):
        corner = affinity.scale(box(0.2, 0.2, 20, 20), sx, sy, origin=(0, 0))
        lamp = quarter.intersection(affinity.translate(corner, gx, gy))
        sheet.paint(lamp, tone("lightstrip") if (sx, sy) == (-1, 1) else tone("rings", 0.05))
    ball = sheet.part(art.disc(gx, gy, BALL_R), tone("guide", -0.10), ink=tone("rings", -0.6))
    sheet.paint(ball.difference(art.disc(gx, gy - 1.0, BALL_R - 0.5)), tone("guide", -0.26))
    fan = Polygon([(gx, gy + 1.5), (gx - 4.0, gy - 9), (gx + 4.0, gy - 9)])
    sheet.paint(fan.intersection(ball), tone("guide", 0.5))
    mark = affinity.scale(art.sign(MESHES, "SpecialLED"), 1.07, 1.07, origin=GUIDE)
    sheet.paint(mark.intersection(ball), tone("mark"))

    # Back and Start.
    for name, shape in small.items():
        inside = sheet.part(shape, tone("small"), 0.42)
        sheet.paint(inside.difference(affinity.translate(shape.buffer(-0.5), 0, 0.5)), tone("small", DEEP))
        sheet.paint(art.sign(MESHES, name + "Icon"), tone("signs"))

    # The letter buttons.
    for name, (letter, plain) in FACES.items():
        at = button[name].centroid
        sign = art.sign(MESHES, name + "-Symbol")
        floor = art.disc(at.x, at.y - 0.1, CAP - 0.55)
        sheet.paint(art.disc(at.x, at.y, CAP + CAP_GAP), HOLE)
        sheet.paint(button[name], tone("buttons", -0.35, plain))
        sheet.paint(floor, tone("buttons", 0, plain))
        sheet.paint(floor.difference(art.disc(at.x, at.y + 1.3, CAP - 0.35)), tone("buttons", 0.22, plain))
        sheet.paint(sign.buffer(0.12), tone("buttons", -0.35, plain))
        sheet.paint(sign, tone(letter))

    sheet.paint(art.sign(MESHES, "ShellSigns"), tone("signs"))
    art.write(os.path.join(out_dir, "XB360_base.png"), sheet.image())

    case = np.concatenate([art.mesh(MESHES, n)[0] for n in ("MainBody", "MotorLeft", "MotorRight")])[:, [0, 2]]
    place = (MESHES, (*case.min(0), *case.max(0)))
    raised = art.lifted(*RAISED)
    parts = [(place, "MainBody-Charger", lowered, "front", gray.difference(face)),
             (place, "MainBody", raised, "front", connector),
             (place, "L1", raised, "front", bumper), (place, "R1", raised, "front", art.flip(bumper)),
             *((place, n, front, "front", face) for n in ("MainBody", "MotorLeft", "MotorRight")),
             *((place, n, art.straight, "front", None) for n in
               ("DPadUp", "DPadDown", "DPadLeft", "DPadRight", "SpecialRing", "Special", "Back", "Start", "B1", "B2", "B3", "B4"))]
    kept = {"XB360_base": (sheet, art.where_on(sheet, parts), None)}
    results = []

    def put(name, target, kind, picture, x, y):
        file = f"XB360_{name}.png"
        art.write(os.path.join(out_dir, file), picture)
        h, w = picture.shape[:2]
        results.append((file, target, kind, x, y, w, h))

    def rest(name, target, kind, one, x, y, parts):
        """A picture of its own that shows at rest, with its maps."""
        put(name, target, kind, one.image(), x, y)
        kept["XB360_" + name] = (one, art.where_on(one, parts), None)

    def pair(name, target, kind, shape):
        """The press picture of a part on the left, and its mirror."""
        picture, x, y = sheet.press(shape)
        put("Left" + name, "Left" + target, kind, picture, x, y)
        put("Right" + name, "Right" + target, kind, picture[:, ::-1], sheet.width - x - picture.shape[1], y)

    line = art.LINE / 2
    seen = trigger.buffer(line).difference(bumper.buffer(line)).difference(connector.buffer(line))
    pair("Trigger_Active", "Trigger", "Trigger", max(getattr(seen, "geoms", [seen]), key=lambda p: p.area))
    both = sheet_of()
    inside = both.part(trigger.intersection(box(-99, bumper.bounds[3] - 4.5, 0, 99)), tone("triggers", LIT))
    both.paint(inside.difference(affinity.translate(inside, -1.5, 0)), tone("triggers", DEEP))
    both.mirror()
    for side, sign, columns in (("Left", -1, (0, half)), ("Right", 1, (half, None))):
        letters = word(side[0] + "T", LETTERS, LETTERS_HEIGHT)
        both.paint(affinity.translate(letters, sign * TRIGGER_SIGN[0], TRIGGER_SIGN[1]), tone("triggers", SEAM))
        rest(side + "Trigger", side + "TriggerBase", "TriggerBase", *both.cut(*columns),
             [(place, f"Shoulder-{side}-Trigger", art.lifted(*TRIGGER), "front", None)])
    for name, mesh in (("A", "B1"), ("B", "B2"), ("X", "B3"), ("Y", "B4")):
        put(name + "_Button", "Button" + name, "Button", *sheet.press(button[mesh].buffer(line)))
    pair("Bumper_Active", "Shoulder", "Button", art.solid(bumper.buffer(line).difference(face.buffer(line))))
    for name in ("Back", "Start"):
        put(name + "Button", "Button" + name, "Button", *sheet.press(small[name].buffer(line)))
    put("GuideButton", "ButtonGuide", "Button", *sheet.press(art.disc(gx, gy, BALL_R + line)))
    for name, at in (("Left", LEFT_STICK), ("Right", RIGHT_STICK)):
        one = sheet_of()
        stick(one, *at)
        rest(name + "Stick", name + "ThumbRing", "StickRing", *one.cut(),
             [(place, mesh, art.straight, "front", None) for mesh in (f"Joystick-{name}-Ring", name + "StickClick")])
    for name, at in (("Left", LEFT_STICK), ("Right", RIGHT_STICK)):
        put(name + "Stick_Click", name + "ThumbButton", "StickClick", *sheet.press(art.disc(*at, HOLLOW_R)))
    # The d-pad is one piece. Each direction is the arm up to the two
    # diagonals through the middle.
    for name, dx, dy in (("Up", 0, 1), ("Down", 0, -1), ("Left", -1, 0), ("Right", 1, 0)):
        sector = Polygon([(0, 0), (40 * (dx + dy), 40 * (dx + dy)), (40 * (dx - dy), 40 * (dy - dx))])
        arm = arms.buffer(art.THIN / 2).intersection(affinity.translate(sector, *DPAD))
        put("D-PAD_" + name, "DPad" + name, "Button", *sheet.press(arm))
    art.keep(out_dir, kept, COLORS)
    return {"base_width": sheet.width, "base_height": sheet.height, "results": results}
