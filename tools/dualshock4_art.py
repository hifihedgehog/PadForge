"""Draw the DualShock 4's 2D art from its own shapes.

The controller is the second version (CUH-ZCT2) with the strip of light in
the touchpad. Every outline of the picture is taken from the meshes of its
3D model (3DModels/DS4/JetBlack) and painted in flat tones with the means of
flat_art.py. Nothing is traced from a photo.

Views. Everything on the front is drawn straight on. From there nothing
shows of the light bar, the name on the top and the USB port, and of L1 and
L2 only a sliver. So what lies behind the touchpad's highest line moves up
with its depth, as it does for the eyes of a player who looks down on the
pad. That brings the top of the rear shell into view with all that is on it,
and the hollows L1 and R1 sit in with their rims. L2 and R2 reach far back
and go by a smaller measure of their own.

Tones. The light edge of the shell and the dark sides of the grips are read
off the direction the surface faces. Each tone is a step of the color of its
region, so the picture can be put together in any colorway.

Signs. The words, the symbols, the arrows and the two logos are the ones of
the model's picture Decal.png, traced where its plates lie. SONY stands on
the head, as it does for the player.

tools/overlay_positions.py imports this and writes DS4Layout from what
build() returns. Rerunning rewrites the pictures it names.
"""
import os
import sys

import cv2
import numpy as np
from scipy.ndimage import gaussian_filter1d, map_coordinates
from shapely import affinity
from shapely.geometry import LineString, Point, Polygon, box
from shapely.ops import unary_union

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import flat_art as art  # noqa: E402

MESHES = os.path.join(art.MODELS, "DS4", "JetBlack")
DECAL = 2048                    # the width and the height of its picture of the signs

SCALE = 9.0                     # canvas pixels per millimeter
MARGIN = 6                      # empty pixels around the picture

# What lies further back than a depth moves up by RISE for each millimeter.
# The depth is that of the touchpad's highest line in the middle, and at the
# shoulders that of the rim in front of L1. The lower half takes no part in
# it. From LOW on the shell takes part the more the higher it is, until it
# does in full at HIGH. Between the touchpad and the light bar it is NAME_RISE
# more, so that the name there can be read. Behind L1 the triggers go by
# TRIGGER_RISE. Of two numbers the first is the one of the middle and the
# second that of the shoulders.
RISE, NAME_RISE, TRIGGER_RISE = 0.9, 0.7, 0.42
DEPTH = (-8.7, -11.8)
LOW, HIGH = -20, (10, 24)
BETWEEN = (30, 44)              # from here to here the middle goes over into the shoulder
PAD_END, BAR_BEGIN, L1_END = -3.42, 0.43, 0.4

LEFT_STICK = (-26.94, -23.91)
CAP_R, HOLE_R = 9.18, 9.95      # a stick's cap and the hole it stands in
CREST = (6.35, 7.4)             # the raised ring on the cap, with the shallow dish inside it
COLLAR_R, FOOT_R = 14.6, 15.85  # the collar around the hole and the foot of its slope
GRIP_ENDS = (38, 50)            # so far down the outline goes over into that of the grips' ends
HOLLOW = (-52, 14, 26)          # the middle of the hollow for L1, how far its walls are, and above what
PLATE = (-53.14, -0.63)
PLATE_R = 20.1                  # the round plate under the d-pad
POINT = 6.7                     # from here on an arm of the d-pad slopes to the middle
L2_NAME = 46.2                  # the height at which the name on L2 stands
BUTTONS = {"B1": (53.18, -13.21), "B2": (65.45, -0.63), "B3": (40.65, -0.63), "B4": (53.18, 11.69)}
BUTTON_R, PS_R = 5.41, 4.62
PS_AT = (0, -25.02)
GAP = 0.42                      # the dark gap around a button
DOTS, DOT_R = ((37, 1.456), (17, 1.375, 18.24)), 0.22    # the touchpad's dots: how many, how far apart, and the highest row
HOLES, HOLE_APART, SPEAKER_R = ((5, -10.8), (4, -13.05), (3, -15.3)), 3.0, 0.77
BEND = 19.94                    # the touchpad turns to the top here, where its strip of light is
LIT = (23.7, 0.46, 0.27)        # how far the strip reaches, and half its width in the middle and at the ends

# The plain colors of the parts, as they are on the real Jet Black one. A
# tone of the picture is a step away from one of them.
COLORS = {"shell": (34, 34, 34), "back": (43, 43, 43), "middle": (34, 34, 34), "buttons": (61, 62, 66),
          "dpad": (62, 63, 66), "sticks": (47, 47, 50), "bumpers": (61, 63, 66), "triggers": (61, 63, 66),
          "touchpad": (23, 23, 23), "small": (61, 62, 66), "guide": (17, 17, 17), "signs": (188, 190, 196),
          "letterA": (146, 185, 231), "letterB": (255, 125, 133), "letterX": (212, 167, 211),
          "letterY": (28, 204, 211), "mark": (255, 255, 255), "backsigns": (150, 151, 158),
          "arrows": (55, 56, 60), "lightstrip": (39, 98, 204)}

SEAM = -0.45                    # a seam inside a part, a step from the color of its surface


# ----------------------------------------------------------------------
#  The view
# ----------------------------------------------------------------------

def ramp(v, begin, end):
    """0 before `begin`, 1 after `end` and a soft way between them."""
    t = np.clip((v - begin) / (end - begin), 0, 1)
    return t * t * (3 - 2 * t)


def across(p, pair):
    """One of the pairs of numbers above at the place of each point."""
    return pair[0] + (pair[1] - pair[0]) * ramp(np.abs(p[:, 0]), *BETWEEN)


def behind_line(p):
    """How far each point lies behind the depth from which it is raised."""
    return np.maximum(0, p[:, 1] - across(p, DEPTH))


def over(p):
    """Seen straight from the front, and from above as well where the
    surface turns to the back."""
    up = RISE * behind_line(p) + NAME_RISE * np.clip(p[:, 1] - PAD_END, 0, BAR_BEGIN - PAD_END) * across(p, (1, 0))
    return np.stack([p[:, 0], p[:, 2] + up * ramp(p[:, 2], LOW, across(p, HIGH))], 1)


def trigger_view(p):
    """The same for what lies behind L1, by its smaller measure."""
    back = np.maximum(0, p[:, 1] - L1_END)
    return np.stack([p[:, 0], p[:, 2] + RISE * (behind_line(p) - back) + TRIGGER_RISE * back], 1)


def from_above(up):
    """The top of a part square on, moved up, for the name on a trigger. It
    gives how far from the viewer a point lies as well."""
    return lambda p: np.stack([p[:, 0], p[:, 1] + up, -p[:, 2]], 1)


def snap(x, y):
    """A place moved to the nearest whole pixel, so that one press picture
    fits each of several buttons."""
    return round(x * SCALE) / SCALE, round(y * SCALE) / SCALE


# ----------------------------------------------------------------------
#  Parts of the model
# ----------------------------------------------------------------------

class Surface:
    """What a viewer sees of the left half and a little beyond the middle, at
    each pixel of a raster."""

    CORNER, SIZE = np.array([-88.0, -78.0]), (int(96 * art.FINE), int(134 * art.FINE))

    def __init__(self):
        names = [n[:-4] for n in sorted(os.listdir(MESHES)) if n.endswith(".obj") and not n.startswith(("Decal", "Motor"))
                 and "-Symbol" not in n and ("Right" not in n or n.startswith("DPad"))]
        picture = cv2.imread(os.path.join(MESHES, "Body.jpg"), cv2.IMREAD_GRAYSCALE)
        points, faces, flat, owner, light, count = [], [], [], [], [], 0
        for i, n in enumerate(names):
            p, f, uv = art.corners(MESHES, n)
            at = np.clip(uv.mean(1) * picture.shape[::-1], 0, np.array(picture.shape[::-1]) - 1).astype(int)
            points.append(p)
            faces.append(f + count)
            flat.append((trigger_view if n.startswith("Shoulder") else over)(p))
            owner.append(np.full(len(f), i))
            light.append(picture[at[:, 1], at[:, 0]])
            count += len(p)
        points, faces, flat, owner, light = (np.concatenate(v) for v in (points, faces, flat, owner, light))
        near = points[faces][:, :, 0].min(1) < 8
        faces, owner, light = faces[near], owner[near], light[near]
        self.normal = art.normals(points, faces)
        self.seen = art.nearest(flat, points[:, 1], faces, self.CORNER, self.SIZE)
        self.part = np.where(self.seen >= 0, owner[self.seen], -1)
        self.light = np.where(self.seen >= 0, light[self.seen], 0)
        self.number = {n: i for i, n in enumerate(names)}
        self.x = self.CORNER[0] + (np.arange(self.SIZE[0]) + 0.5) / art.FINE
        self.y = self.CORNER[1] + (np.arange(self.SIZE[1])[:, None] + 0.5) / art.FINE

    def of(self, *names):
        """Where these parts show."""
        return np.isin(self.part, [self.number[n] for n in names])

    def within(self, shape):
        return art.stencil(shape, self.CORNER, self.SIZE)

    def shape(self, where):
        return art.trace(where.astype(np.uint8), self.CORNER, art.FINE)

    def toned(self, where, rule, calm, blur=1.2, small=12):
        """The part of an area whose surface faces as `rule` says, which
        takes the three numbers of the direction. Its edge is a calm line
        that runs straight on out of the area, since the direction at the
        area's edge goes on for a few millimeters. Pieces below `small`
        square millimeters are left out."""
        near = cv2.distanceTransform((~where).astype(np.uint8), cv2.DIST_L2, 5) < 2.6 * max(blur, 0.5) * art.FINE
        toward = np.moveaxis(art.facing(self.seen, self.normal, where, blur), 2, 0)
        shape = art.smooth(self.shape(rule(*toward) & near), calm, corner=180)
        return unary_union([p for p in getattr(shape, "geoms", [shape]) if p.area > small])


def plate(name, project, place=None):
    """A plate of the model that carries a print: its points, seen in a
    projection, its triangles and their corners on Decal.png, in its pixels.
    `place` is the box of one plate on that picture, where a mesh has
    several."""
    points, faces, uv = art.corners(MESHES, name)
    at = uv * DECAL
    if place is not None:
        inside = ((at >= np.array(place[:2]) - 2) & (at <= np.array(place[2:]) + 2)).all((1, 2))
        faces, at = faces[inside], at[inside]
    return points, project(points)[:, :2], faces, at


def ground(name, project, place=None):
    """The outline of such a plate."""
    _, flat, faces, _ = plate(name, project, place)
    return art.union(flat[faces.ravel()], np.arange(faces.size).reshape(-1, 3))


def printed(name, project, place=None):
    """What is printed on such a plate, as a shape: the opaque part of
    Decal.png."""
    points, flat, faces, at = plate(name, project, place)
    picture, res = cv2.imread(os.path.join(MESHES, "Decal.png"), cv2.IMREAD_UNCHANGED)[..., 3].astype(np.float32), art.SIGN_FINE
    corner = flat[faces].min((0, 1)) - 0.2
    size = np.ceil((flat[faces].max((0, 1)) + 0.2 - corner) * res).astype(int)
    seen = art.nearest(flat, points[:, 1], faces, corner, size, res)
    y, x = np.nonzero(seen >= 0)
    t, q = seen[y, x], np.stack([x + 0.5, y + 0.5], 1) / res + corner
    a, b, d = flat[faces[t, 1]] - flat[faces[t, 0]], flat[faces[t, 2]] - flat[faces[t, 0]], q - flat[faces[t, 0]]
    area = a[:, 0] * b[:, 1] - b[:, 0] * a[:, 1]
    v, w = (d[:, 0] * b[:, 1] - b[:, 0] * d[:, 1]) / area, (a[:, 0] * d[:, 1] - d[:, 0] * a[:, 1]) / area
    where = at[t, 0] * (1 - v - w)[:, None] + at[t, 1] * v[:, None] + at[t, 2] * w[:, None]
    ink = np.zeros((size[1], size[0]), np.float32)
    ink[y, x] = map_coordinates(picture, [where[:, 1] - 0.5, where[:, 0] - 0.5], order=1, mode="nearest")
    shape = art.trace((ink > 127).astype(np.uint8), corner, res)
    return art.smooth(shape, 0.03, corner=30, reach=0.2, step=0.02)


# ----------------------------------------------------------------------
#  Shapes
# ----------------------------------------------------------------------

def body_of(surface):
    """The outline of the two shells with the hollows for L1 and R1, and the
    part of it that is the front shell. A hollow begins at the inner edge of
    its rim."""
    skin = surface.of("MainBody", "MainBodyBack", "Aux-Port")
    x, _, z = np.moveaxis(np.where(skin[..., None], surface.normal[surface.seen], 0), 2, 0)
    wall = (x * np.sign(HOLLOW[0] - surface.x) > 0.5) & (z < 0.5) & (np.abs(surface.x - HOLLOW[0]) < HOLLOW[1]) & (surface.y > HOLLOW[2])
    shape = art.smooth(art.whole(art.solid(surface.shape(skin & ~wall))), 0.7)
    # The ends of the grips are the coarsest part of the mesh and take the
    # most smoothing.
    line = art.even(np.array(shape.exterior.coords), 0.05)[:-1]
    calm = gaussian_filter1d(line, 2.2 / 0.05, axis=0, mode="wrap")
    share = ramp(-line[:, 1:], *GRIP_ENDS)
    body = art.whole(Polygon(line * (1 - share) + calm * share).buffer(0))
    face = art.whole(art.smooth(art.whole(art.solid(surface.shape(surface.of("MainBody", "Aux-Port") & ~wall))), 1.0))
    # Between the sticks the seam runs a hair above the lower edge. It is one
    # line with it there.
    return body, face.union(body.intersection(box(-20, -60, 20, -25)))


def view_of(name, project, sigma=0.5):
    """A part's outline in a raised view."""
    points, faces = art.mesh(MESHES, name)
    return art.solid(art.smooth(art.union(project(points), faces), sigma))


def arm_of(surface, name, dx, dy):
    """An arm of the d-pad as far as it shows, since its foot is wider and
    lies under the plate, and the part of it that slopes to the middle."""
    shape = art.solid(art.smooth(surface.shape(surface.of(name)), 0.3))
    x, y = (at - way * POINT for at, way in zip(PLATE, (dx, dy)))
    return shape, shape.intersection(art.disc(x, y, 2 * POINT))


def crescent(x, y, r, width):
    """The upper edge of a disc, where the light falls on it."""
    return art.disc(x, y, r).difference(art.disc(x, y - width, r))


def pill(x0, y0, x1, y1):
    """A bar with round ends."""
    r = (y1 - y0) / 2
    return LineString([(x0 + r, y0 + r), (x1 - r, y0 + r)]).buffer(r, 32)


def lit_strip():
    """The strip of light in the touchpad: thick in the middle and thinner
    to its ends, which are round."""
    (far, middle, end), y = LIT, BEND
    x = np.linspace(-far + end, far - end, 121)
    r = end + (middle - end) * (1 - (x / far) ** 2)
    return Polygon([*zip(x, y + r), *zip(x[::-1], y - r[::-1])]).union(art.disc(x[0], y, end)).union(art.disc(x[-1], y, end))


# ----------------------------------------------------------------------
#  The picture
# ----------------------------------------------------------------------

# The plates of Decal.obj by the boxes they show on Decal.png.
WORDS = (1689, 270, 1976, 372), (1626, 736, 1993, 836)          # SHARE and OPTIONS
ARROWS = (1607, 496, 1802, 652), (1375, 500, 1570, 657), (1831, 497, 2026, 653), (698, 614, 893, 770)
SONY, PS = (1216, 258, 1604, 376), (1313, 675, 1606, 989)
SMALL = (733, 1196, 1200, 1314)    # EXT and the headset over the socket
STRIP = (114, 26, 1923, 153)
SYMBOLS = {"B1": "letterA", "B2": "letterB", "B3": "letterX", "B4": "letterY"}

# What no colorway changes: the light bar on the top, which is lit, the metal
# of the USB port and the socket at the lower edge.
BAR, BAR_MIDDLE, METAL = (0, 66, 226), (20, 122, 255), (150, 152, 158)
SOCKET, SOCKET_WALL = (26, 26, 28), (58, 58, 61)
RAISED, NAMES = 0.13, -0.6      # the lit edge of a button, and the names that are sunk into L1 to R2
FAINT = 0.35                    # how strong EXT and the headset are printed


def build(out_dir):
    """Draw the base and every press picture, and return where each of them
    stands on the base."""
    surface = Surface()
    line = art.LINE / 2
    body, face = body_of(surface)
    l1, divider, trigger = view_of("L1", over), view_of("Shoulder-Left-Middle", trigger_view), view_of("Shoulder-Left-Trigger", trigger_view)
    pad = view_of("Screen", over)
    bar = art.whole(art.smooth(surface.shape(surface.of("Triangle")), 0.5, corner=180))
    arms = {n: arm_of(surface, n, dx, dy) for n, dx, dy in (("DPadUp", 0, 1), ("DPadDown", 0, -1), ("DPadLeft", -1, 0), ("DPadRight", 1, 0))}
    share = art.outline(MESHES, "Back")
    x, y = snap(*share.envelope.centroid.coords[0])
    share = art.place(share, x, y)
    keys = {"Back": share, "Start": art.flip(share), **{n: art.disc(*snap(*at), BUTTON_R) for n, at in BUTTONS.items()}}
    sticks = [snap(side * LEFT_STICK[0], LEFT_STICK[1]) for side in (1, -1)]

    left, low, _, _ = body.buffer(line).bounds
    high = trigger.buffer(line).bounds[3]
    half, above = (int(np.ceil(v * SCALE)) + MARGIN for v in (-left, high))
    height = above + int(np.ceil(-low * SCALE)) + MARGIN

    def sheet_of():
        return art.Sheet(2 * half, height, (half, above), SCALE, COLORS)

    tone = art.Tone

    # The tones of the shell. The plate and the collar are surfaces of their
    # own and count out.
    skin = surface.of("MainBody", "MainBodyBack")
    edge = skin & (surface.normal[surface.seen][..., 2] > 0.97) & (surface.y > 12) & (surface.x < -34)
    open_skin = skin & ~edge & ~surface.within(unary_union([art.disc(*PLATE, PLATE_R + 0.2), art.disc(*LEFT_STICK, FOOT_R + 0.2)]))
    light = surface.toned(open_skin, lambda x, y, z: 0.8 * z - 0.45 * x > 0.35, 2.0)
    # Right of the plate it ends in a level line, as high as the plate.
    light = light.difference(box(PLATE[0], -100, 100, 100)).union(box(PLATE[0], PLATE[1] + PLATE_R, 100, 100))
    dark = surface.toned(open_skin, lambda x, y, z: 0.8 * x - 0.6 * z > 0.42, 3.0).intersection(box(-100, -100, -20, -12))
    # It fills the corner between the plate and the collar, and its edge is
    # one even course down the grip.
    foot = art.disc(*LEFT_STICK, FOOT_R)
    dark = art.solid(art.smooth(dark.union(foot).buffer(9).buffer(-9), 4.0, corner=180)).difference(foot)
    rim = max(art.smooth(surface.shape(edge), 0.3).geoms, key=lambda p: p.area)
    top = surface.toned(surface.of("L1"), lambda x, y, z: z > 0.6, 0.6, 0.4)
    slope = surface.toned(surface.of("Shoulder-Left-Trigger"), lambda x, y, z: y < -0.25, 0.6, 0.4)

    sheet = sheet_of()
    sheet.paint(l1.buffer(1.3).union(affinity.scale(divider, 1.12, 1)), art.WELL)
    sheet.part(divider, tone("bumpers", -0.12))
    within = sheet.part(l1, tone("bumpers"))
    sheet.paint(top.intersection(within), tone("bumpers", 0.1))
    inside = sheet.part(body, tone("back"))
    front = face.intersection(body)
    sheet.paint(body.buffer(line).difference(inside).intersection(front.buffer(0.3)), tone("shell", art.INK_STEP))
    sheet.paint(front.intersection(inside), tone("shell"))
    for shape, step in ((light.intersection(front), 0.07), (dark, -0.14), (rim, 0.15)):
        sheet.paint(shape.intersection(inside).difference(front), tone("back", step))
        sheet.paint(shape.intersection(inside).intersection(front), tone("shell", step))
    sheet.paint(LineString(front.exterior.coords).buffer(art.THIN / 2).intersection(inside), tone("shell", SEAM))
    sheet.mirror()

    # The light bar and the USB port on the top.
    sheet.paint(bar.buffer(art.THIN), tone("back", art.INK_STEP))
    sheet.paint(bar, BAR)
    sheet.paint(bar, BAR_MIDDLE, lambda x, z: np.clip(1 - (x / 26) ** 2, 0, 1))
    metal = art.whole(art.smooth(surface.shape(skin & (surface.light > 110) & (np.abs(surface.x) < 6) & (surface.y > 30)), 0.15))
    sheet.paint(box(-6.2, metal.bounds[1] - 0.25, 6.2, 60).buffer(-0.8).buffer(0.8).intersection(body.buffer(-line)), tone("back", -0.4))
    sheet.paint(metal, METAL)
    sheet.paint(metal.buffer(-0.28), art.WELL)

    for side in (1, -1):
        x, y = snap(side * PLATE[0], PLATE[1])
        sheet.paint(art.disc(x, y, PLATE_R + art.THIN / 2), tone("shell", SEAM))
        sheet.paint(art.disc(x, y, PLATE_R - art.THIN / 2), tone("middle"))
    for x, y in sticks:
        # At the lower edge the slope of the collar goes on to the outline.
        foot, slope_ = (art.disc(x, y, r).union(art.disc(x, y - 1, r)).intersection(inside) for r in (FOOT_R + 0.1, FOOT_R - 0.15))
        sheet.paint(foot, tone("shell", SEAM))
        sheet.paint(slope_, tone("shell", -0.16))
        sheet.paint(art.disc(x, y, COLLAR_R), tone("shell", 0.04))
        sheet.paint(crescent(x, y, COLLAR_R, 1.1), tone("shell", 0.14))
        sheet.paint(art.disc(x, y, HOLE_R), art.WELL)
        sheet.paint(art.disc(x, y, HOLE_R - 1), tone("sticks", -0.45))

    # The socket for the headset and the charging base.
    sheet.paint(pill(-9.05, -36.46, 8.9, -34.26).intersection(body.buffer(-line)), SOCKET_WALL)
    sheet.paint(pill(-9.05, -37.0, 8.9, -34.8).intersection(body.buffer(-line)), SOCKET)
    sheet.paint(pill(-7.63, -36.25, 3.34, -35.05), art.WELL)
    sheet.paint(pill(5.37, -36.25, 8.29, -35.05), art.WELL)

    within = sheet.part(pad, tone("touchpad"))
    sheet.paint(within.intersection(box(-100, BEND, 100, 100)), tone("touchpad", 0.1))
    bright = within.buffer(-0.12)
    sheet.paint(bright.difference(bright.buffer(-0.26)).intersection(box(-100, -100, 100, BEND)), tone("touchpad", 0.24))
    (across_, dx), (down, dy, first) = DOTS
    sheet.paint(unary_union([Point((i - (across_ - 1) / 2) * dx, first - k * dy).buffer(DOT_R, 8)
                             for i in range(across_) for k in range(down)]), tone("touchpad", 0.13))
    strip = lit_strip()
    sheet.paint(strip, tone("lightstrip", -0.4))
    sheet.paint(strip, tone("lightstrip", 0.14), lambda x, z: np.clip(1 - np.abs(x / LIT[0]) ** 1.6, 0, 1))
    for count, y in HOLES:
        for i in range(count):
            sheet.paint(art.disc((i - (count - 1) / 2) * HOLE_APART, y, SPEAKER_R), art.WELL)

    # The buttons, each in a dark gap and with a lit edge.
    for name, (shape, sloped) in arms.items():
        sheet.paint(shape.buffer(GAP), art.WELL)
        sheet.paint(shape, tone("dpad", RAISED))
        face_ = shape.buffer(-0.62)
        sheet.paint(face_, tone("dpad"))
        sheet.paint(sloped.intersection(face_), tone("dpad", -0.14))
    for name, shape in keys.items():
        region = "buttons" if name in BUTTONS else "small"
        sheet.paint(shape.buffer(GAP), art.WELL)
        sheet.paint(shape, tone(region, RAISED))
        sheet.paint(shape.buffer(-0.5), tone(region))
    x, y = snap(*PS_AT)
    sheet.paint(art.disc(x, y, PS_R + GAP), art.WELL)
    sheet.paint(art.disc(x, y, PS_R), tone("guide", 0.26))
    sheet.paint(art.disc(x, y, PS_R - 0.34), tone("guide"))
    sheet.paint(crescent(x, y, PS_R - 0.34, 0.9), tone("guide", 0.1))

    for name, region in SYMBOLS.items():
        sheet.paint(printed(name + "-Symbol", art.straight), tone(region))
    for region, places in (("signs", WORDS), ("arrows", ARROWS), ("mark", (PS,)), ("backsigns", (SONY,))):
        for place in places:
            sheet.paint(printed("Decal", over, place), tone(region))
    sheet.paint(printed("Decal", over, SMALL), tone("signs"), lambda x, z: FAINT)
    for name in ("Decal-L1", "Decal-R1"):
        sheet.paint(printed(name, over), tone("bumpers", NAMES))
    art.write(os.path.join(out_dir, "DS4_V2_base.png"), sheet.image())

    # L2 and R2 at rest stand behind everything, in a picture of their own.
    # Their names are drawn as they are from above.
    names = {n: "Decal-Shoulder-" + n + "-Trigger" for n in ("Left", "Right")}
    low, high = printed(names["Left"], from_above(0)).bounds[1::2]
    above_l2 = from_above(L2_NAME - (low + high) / 2)
    back = sheet_of()
    within = back.part(trigger, tone("triggers"))
    back.paint(slope.intersection(within), tone("triggers", 0.12))
    back.mirror()
    for name in names.values():
        back.paint(printed(name, above_l2), tone("triggers", NAMES))

    looks, results = {}, []

    def put(file, target, kind, picture, x, y):
        art.write(os.path.join(out_dir, file + ".png"), picture)
        results.append((file + ".png", target, kind, x, y, picture.shape[1], picture.shape[0]))

    def keep(file, drawn, parts, signs=()):
        """What a colorway needs to dress a picture: the parts of the model
        it shows and the plates with a print, each with its projection and
        the shape it is seen in."""
        looks[file] = drawn, *(art.where_on(drawn, [(MESHES, *part[:2], atlas, part[2]) for part in which]) if which else None
                               for which, atlas in ((parts, "body"), (signs, "signs")))

    def pair(files, targets, kind, picture, x, y):
        """A picture on the left and its mirror image on the right."""
        put(files[0], targets[0], kind, picture, x, y)
        put(files[1], targets[1], kind, picture[:, ::-1], sheet.width - x - picture.shape[1], y)

    # Each press picture covers its part with the outline, as far as it shows.
    hidden = unary_union([body, divider, l1]).buffer(line)
    pair(("DS4_L2-Active", "DS4_R2-Active"), ("LeftTrigger", "RightTrigger"), "Trigger", *sheet.press(art.solid(trigger.buffer(line).difference(hidden))))
    for file, side, columns, shape in (("DS4_L2", "Left", (0, half), trigger), ("DS4_R2", "Right", (half, None), art.flip(trigger))):
        one, x, y = back.cut(*columns)
        put(file, side + "TriggerBase", "TriggerBase", one.image(), x, y)
        keep(file, one, [("Shoulder-" + side + "-Trigger", trigger_view, shape)], [(names[side], above_l2, None)])
    for target, name in (("ButtonA", "B1"), ("ButtonB", "B2"), ("ButtonX", "B3"), ("ButtonY", "B4")):
        put("DS4_Face_Button", target, "Button", *sheet.press(keys[name].buffer(line)))
    for name, (shape, _) in arms.items():
        put("DS4_D-PAD_" + name[4:], name, "Button", *sheet.press(shape.buffer(line)))
    pair(("DS4_L1-Active", "DS4_R1-Active"), ("LeftShoulder", "RightShoulder"), "Button",
         *sheet.press(art.solid(l1.buffer(line).difference(body.buffer(line)))))
    for target, name in (("ButtonBack", "Back"), ("ButtonStart", "Start")):
        put("DS4_OptionsShare_Button", target, "Button", *sheet.press(keys[name].buffer(line)))
    put("DS4_Home_Button", "ButtonGuide", "Button", *sheet.press(art.disc(*snap(*PS_AT), PS_R + line)))

    # The sticks stand over their wells. They move, so they are pictures of
    # their own.
    for (x, y), side in zip(sticks, ("Left", "Right")):
        one = sheet_of()
        cap(one, x, y)
        one, *at = one.cut()
        put("DS4_V2_" + side + "AnalogStick", side + "ThumbRing", "StickRing", one.image(), *at)
        keep("DS4_V2_" + side + "AnalogStick", one, [("Joystick-" + side + "-Ring", art.straight, art.disc(x, y, CAP_R))])
    for (x, y), side in zip(sticks, ("Left", "Right")):
        put("DS4_AnalogStick_Click", side + "ThumbButton", "StickClick", *sheet.press(art.disc(x, y, CREST[1])))

    # The touchpad's press picture goes by the name that the program reads.
    # Its touch surface ends where it turns to the top.
    picture, x, y = sheet.press(pad.buffer(line))
    art.write(os.path.join(out_dir, "DS4_Touchpad_Click.png"), picture)
    results.append(("", "TouchpadClick", "Button", x, y, picture.shape[1], picture.shape[0]))
    x0, y0, x1, _ = pad.buffer(-line).bounds
    left, top = (int(round(v)) for v in (x0 * SCALE + half, above - BEND * SCALE))
    results.append(("", "Touchpad", "Touchpad", left, top, int(round((x1 - x0) * SCALE)), int(round((BEND - y0) * SCALE))))

    # The light bar's color is the program's to show. These two pictures say
    # where it does and how strong. They reach half a pixel over the painted
    # light, so that none of its blue is left around another color.
    for name, shape, fade in (("Front", strip, lambda x, z: 1 - 0.3 * (x / LIT[0]) ** 2), ("Rear", bar, None)):
        picture, x, y = lamp(sheet, shape.buffer(0.5 / SCALE), fade)
        art.write(os.path.join(out_dir, "DS4_Lightbar_" + name + ".png"), picture)
        print(f"  DS4_Lightbar_{name}.png at {x}, {y}, {picture.shape[1]} x {picture.shape[0]}")

    parts = [("Shoulder-Left-Middle", trigger_view, divider), ("Shoulder-Right-Middle", trigger_view, art.flip(divider)),
             ("L1", over, l1), ("R1", over, art.flip(l1)), ("MainBodyBack", over, body), ("MainBody", over, front), ("Screen", over, pad),
             *((side + "StickClick", art.straight, art.disc(x, y, HOLE_R)) for (x, y), side in zip(sticks, ("Left", "Right"))),
             *((name, art.straight, shape) for name, (shape, _) in arms.items()), *((name, art.straight, shape) for name, shape in keys.items()),
             ("Special", art.straight, art.disc(*snap(*PS_AT), PS_R))]
    plates = unary_union([ground("Decal", over, place) for place in (*WORDS, *ARROWS, SONY, PS, SMALL, STRIP)])
    keep("DS4_V2_base", sheet, parts, [("Decal", over, plates), *((name + "-Symbol", art.straight, None) for name in SYMBOLS),
                                       ("Decal-L1", over, None), ("Decal-R1", over, None)])
    art.keep(out_dir, looks, COLORS)
    return {"base_width": sheet.width, "base_height": sheet.height, "results": results}


def lamp(sheet, shape, fade):
    """A white picture of a lamp, as strong as its light is, and the pixel
    its corner stands at."""
    drawn = art.Sheet(sheet.width, sheet.height, sheet.origin, SCALE)
    drawn.paint(shape, (255, 255, 255), fade)
    one, x, y = drawn.cut()
    return one.image(), x, y


def cap(sheet, x, y):
    """A stick from above: the raised ring, and inside it the shallow dish,
    with the shadow of the ring on its upper edge."""
    sheet.part(art.disc(x, y, CAP_R), art.Tone("sticks"))
    sheet.paint(art.disc(x, y, CREST[1]), art.Tone("sticks", 0.13))
    sheet.paint(art.disc(x, y, CREST[0]), art.Tone("sticks", -0.3))
    sheet.paint(art.disc(x, y - 0.35, CREST[0] - 0.35), art.Tone("sticks", -0.08))
