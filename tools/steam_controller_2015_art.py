"""Draw the 2015 Steam Controller's 2D art from its own shapes.

PadForge's 3D model of this controller is Valve's own CAD, so every outline
of the picture is taken from those meshes (3DModels/SteamController) and
painted in flat tones with the means of flat_art.py, as the 2026
controller's is. Nothing is traced from a photo.

Views. The body and everything on its front are drawn straight on. From
there a bumper shows a sliver and a trigger nothing, so these two have
projections of their own that raise them over the upper edge.

Materials. The model keeps the dull shell and the polished face apart. The
plate with the stick and the buttons stands out of that face, and its side
shows along its lower edge. Above the plate the face turns up into the
light, where it is no longer black but a little darker than the plate.

Colorways. Every surface is painted in a tone of its region, the one the 3D
model gives the part: the polished face, the plate and the cone around the
stick are the shell, the cross is the trackpad, and the grip buttons are the
back. The polished face is black until a colorway says what the shell is. The
model has no atlas: a picture for the front or the back lies on it by its
place, so each pixel keeps which place of the front it shows. The well of the
stick belongs to no region and stays as it is.

Mirrors. The shell, the trackpads, the bumpers, the triggers, Back, Start
and the grip buttons are drawn on the left and mirrored pixel by pixel. The
cross in the left trackpad, the stick, the letters and the printed signs are
drawn on top of that.

Grip buttons. Each is a long wing of the cover on the back and carries no
name. They stand beside the grips at their own height, in the outline they
have from behind, turned over so the left one stands on the left, and a
little larger than they are.

PadForge's own marks. The controller has no d-pad and one stick. SDL reads
its left trackpad as the d-pad and its right one as the right stick
(SDL_hidapi_steam.c), so the picture shows both on the trackpads, in thin
light lines that no part of the controller has: the borders of the four
directions on the left one and a second stick on the right one. The same
line runs along the edge of each grip button. On a colorway's light trackpad
a light line could not be seen, so there each has a dark one beside it.

tools/overlay_positions.py imports this and writes SteamControllerLayout
from what build() returns. Rerunning rewrites every SC_* file.
"""
import os
import sys

import cv2
import numpy as np
from scipy.ndimage import gaussian_filter1d, median_filter
from shapely import affinity
from shapely.geometry import LineString, Point, Polygon, box
from shapely.geometry.polygon import orient
from shapely.ops import unary_union

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import flat_art as art  # noqa: E402

MESHES = os.path.join(art.MODELS, "SteamController")
SHELL = ("MainBody", "MainBody-Gloss")
LEFT_PAD = ("LeftPadTouch", "DPadUp", "DPadDown", "DPadLeft", "DPadRight")

SCALE = 9.5                     # canvas pixels per millimeter
MARGIN = 6                      # empty pixels around the picture

BUMPER = art.lifted(0.2, -10.0)
TRIGGER = art.lifted(0.35, 0.0, 11.1)

STICK = (-18.4, -14.18)         # the stick's center
CAP_R, DISH_R = 8.85, 6.65      # its rubber ring and the dish inside it
WELL_R, FOOT_R = 9.2, 13.1      # the well it stands in and the foot of the cone around that

REAR_SCALE = 1.1                # the grip buttons beside the grips
REAR_GAP = 4.2                  # between a grip button and the grip

# The real colors of the regions, as the 3D model has them.
BLACK, GRAY, PALE, GLOSS = (32, 34, 36), (38, 39, 42), (58, 59, 61), (14, 15, 16)
LETTERS = {"B1": (124, 182, 59), "B2": (255, 95, 75), "B3": (106, 196, 246), "B4": (250, 165, 31)}
COLORS = {"shell": BLACK, "back": BLACK, "bumpers": GRAY, "triggers": GRAY, "touchpad": PALE, "sticks": (26, 27, 29),
          "buttons": GLOSS, "small": GLOSS, "guide": GLOSS, "signs": (128, 130, 132), "mark": (212, 212, 212),
          "letterA": LETTERS["B1"], "letterB": LETTERS["B2"], "letterX": LETTERS["B3"], "letterY": LETTERS["B4"]}

# What the surfaces are painted in: the region, the tone in the controller's
# own look, and how much lighter or darker than the region a colorway has it.
BODY, EDGE = art.drawn("shell", art.BODY), art.drawn("shell", art.EDGE, 0.08)
FACE = art.drawn("shell", (25, 25, 28), -0.08)              # the polished face
FACE_EDGE = art.drawn("shell", (45, 46, 50), -0.03)         # where it turns under
FACE_TOP = art.drawn("shell", (43, 44, 48), -0.03)          # where it turns up, above the plate
PLATE = art.drawn("shell", (56, 57, 62))                    # the plate with the stick and the buttons
PLATE_EDGE = art.drawn("shell", (64, 65, 71), 0.08)         # its upper edge
PLATE_SIDE = art.drawn("shell", (36, 37, 40), -0.2)         # its side, below
CONE_LINE, CONE = art.drawn("shell", art.SEAM, -0.3), art.drawn("shell", art.COLLAR, 0.05)
PAD, PAD_RIM = art.drawn("touchpad", (40, 41, 45)), art.drawn("touchpad", art.PAD_RIM, 0.08)
PAD_SHADE = art.drawn("touchpad", (32, 33, 36), -0.1)       # the shade its rim throws into the dish
CROSS = art.drawn("touchpad", (33, 34, 37), -0.08)          # the cross in the left trackpad
CROSS_EDGE = art.drawn("touchpad", (22, 22, 25), -0.3)
BUMPER_FRONT, BUMPER_TOP = art.drawn("bumpers", art.BUMPER, -0.14), art.drawn("bumpers", art.BUMPER_TOP)
TRIGGER_FRONT, TRIGGER_TOP = art.drawn("triggers", art.TRIGGER, -0.2), art.drawn("triggers", art.TRIGGER_TOP, -0.06)
GRIP = art.drawn("back", art.BUMPER)
SMALL, GUIDE, BUTTON = art.drawn("small", art.DULL), art.drawn("guide", art.GLOSS), art.drawn("buttons", art.GLOSS)
RUBBER, KNURL, DISH = art.drawn("sticks", art.RUBBER), art.drawn("sticks", art.KNURL, -0.14), art.drawn("sticks", art.DISH, -0.1)
SIGNS = {"B1": "letterA", "B2": "letterB", "B3": "letterX", "B4": "letterY"}
LOGO, ARROW = art.drawn("mark", art.SIGN), art.drawn("signs", (160, 161, 165))      # Steam's sign, the arrows on Back and Start

CORE = 0.32                     # the middle of the left trackpad, which no direction takes
MARK = 0.36                     # width of a line of PadForge's own
BESIDE, DARK = 0.2, 0.34        # the dark line beside it in a colorway: its width and how strong it is
UNDER = 0.05                    # how far a lit part reaches under the one before it, so no gap shows


def mesh(name):
    """A part's points and triangles. The walls inside the shell are a file
    of their own, and they belong to it here, since they hide what lies
    behind them."""
    points, faces = art.mesh(MESHES, name)
    if os.path.exists(os.path.join(MESHES, name + "-Inside.obj")):
        more, walls = art.mesh(MESHES, name + "-Inside")
        points, faces = np.concatenate([points, more]), np.concatenate([faces, walls + len(points)])
    return points, faces


class View:
    """What a window of the front shows: the part and the triangle at each
    pixel. `window` is its left, lower, right and upper edge."""

    def __init__(self, names, window, res=art.FINE, behind=False):
        points, faces, part, first = [], [], [], 0
        for i, name in enumerate(names):
            p, f = mesh(name)
            points.append(p)
            faces.append(f + first)
            part.append(np.full(len(f), i))
            first += len(p)
        points, faces, part = (np.concatenate(v) for v in (points, faces, part))
        at = points[faces]
        x, z = at[..., 0], at[..., 2]
        near = (x.max(1) > window[0]) & (x.min(1) < window[2]) & (z.max(1) > window[1]) & (z.min(1) < window[3])
        faces, part = faces[near], part[near]
        self.names, self.res = list(names), res
        self.corner = np.array(window[:2], float)
        self.size = tuple(int(round((window[i + 2] - window[i]) * res)) for i in (0, 1))
        depth = -points[:, 1] if behind else points[:, 1]
        self.seen = art.nearest(art.straight(points), depth, faces, self.corner, self.size, res)
        self.part = np.where(self.seen >= 0, part[self.seen], -1)
        self.normal = art.normals(points, faces)
        self.points, self.faces = points, faces

    def of(self, *names):
        """The pixels that show one of these parts."""
        return np.isin(self.part, [self.names.index(n) for n in names])

    def inside(self, shape):
        return art.stencil(shape, self.corner, self.size, self.res)

    def shape(self, where):
        return art.trace(where.astype(np.uint8), self.corner, self.res)

    def facing(self, where, blur):
        return art.facing(self.seen, self.normal, where, blur, self.res)

    def depth(self):
        """How far back the surface lies at each pixel."""
        x = self.corner[0] + (np.arange(self.size[0]) + 0.5) / self.res
        z = self.corner[1] + (np.arange(self.size[1])[:, None] + 0.5) / self.res
        n, p = self.normal[self.seen], self.points[self.faces[self.seen][..., 0]]
        side = np.where(np.abs(n[..., 1]) < 1e-6, 1e-6, n[..., 1])
        return x, z, p[..., 1] - (n[..., 0] * (x - p[..., 0]) + n[..., 2] * (z - p[..., 2])) / side


def rim(body):
    """The left half of the body's outline, from the middle of its top down
    to the middle of the bridge, and the direction into the body at each
    point of it."""
    ring = art.even(np.array(orient(body).exterior.coords), 0.1)[:-1]
    x0, z0, x1, z1 = body.intersection(box(0, -100, 0.1, 100)).bounds
    first, last = (int(np.argmin(np.hypot(ring[:, 0] - 1, ring[:, 1] - z))) for z in (z1, z0))
    run = np.roll(ring, -first, 0)[:(last - first) % len(ring) + 1]
    along = np.gradient(art.soften(run, 8), axis=0)
    return run, np.stack([-along[:, 1], along[:, 0]], 1) / np.hypot(*along.T)[:, None]


def strip(view, run, into, where, widest, calm=6.0):
    """The strip along that outline that `where` marks. Its width is evened
    out over `calm` millimeters, and it runs out to a point."""
    steps = np.arange(0.3, 9, 0.05)
    at = ((run[:, None] + into[:, None] * steps[:, None] - view.corner) * view.res).astype(int)
    at = np.clip(at, 0, np.array(view.size) - 1)
    marked = where[at[..., 1], at[..., 0]]
    wide = np.where(marked[:, 0], steps[np.argmin(np.pad(marked, ((0, 0), (0, 1))), 1)], 0)
    wide = gaussian_filter1d(np.minimum(median_filter(wide, 61, mode="nearest"), widest), calm / 0.1, mode="nearest")
    wide = np.maximum(0, wide - 0.2)
    return Polygon([*run, *(run + into * wide[:, None])[::-1]]).buffer(0)


def seam(view, gloss):
    """The polished face: all that lies inside the line where it meets the
    dull shell, from the middle of the top down to the foot of the grip and
    on past the edge of the body."""
    ring = np.array(orient(art.solid(view.shape(gloss))).exterior.coords)[:-1]
    first = int(np.argmax(np.where(ring[:, 0] > 0.5, ring[:, 1], -99)))
    ring = np.roll(ring, -first, 0)
    line = art.soften(art.even(ring[:int(np.argmin(ring[:, 1])) + 1], 0.05), 3 / 0.05)
    line = np.concatenate([line, [line[-1] + (line[-1] - line[-60]) * 4]])
    return art.whole(Polygon([*line, (1, line[-1][1])]).buffer(0))


def lower_edge(view, where, pad):
    """The lower edge of a field in the middle of the face, from the middle
    line to the trackpad and on in a straight line beneath that."""
    ring = np.array(orient(art.solid(view.shape(where)), -1).exterior.coords)[:-1]
    ring = np.roll(ring, -int(np.argmin(np.where(ring[:, 0] > 0.5, ring[:, 1], 99))), 0)
    line = art.even(ring, 0.05)
    line = line[:int(np.argmax([pad.exterior.distance(Point(p)) < 2 for p in line]))]
    line = art.soften(line, 0.5 / 0.05)
    return np.concatenate([line, [line[-1] + (line[-1] - line[-100])]])


def shell(pad):
    """The body, the strip of it that turns away, the polished face, the
    strips of that which turn under and up, the plate with the buttons, its
    flat top, and how high the plate reaches."""
    view = View((*SHELL, "Back", "Special", *LEFT_PAD), (-83, -73, 1, 42))
    dull, gloss, on = view.of("MainBody"), view.of("MainBody-Gloss"), view.seen >= 0
    body = art.whole(art.smooth(art.whole(view.shape(dull | gloss)), 0.7))
    face = seam(view, gloss)
    run, into = rim(body)
    # Light falls on the shell from above, so the strip is as wide at the
    # top, where the shell turns quickly, as at the side, and it runs out
    # where the grip turns under.
    n = view.facing(dull, 0.6)
    turned = n[..., 1] + 0.62 + 0.45 * np.maximum(0, n[..., 2]) + 1.5 * np.minimum(0, n[..., 2] + 0.05) > 0
    edge = strip(view, run, into, dull & turned, 2.8)
    n = view.facing(gloss, 0.6)
    under = strip(view, run, into, gloss & (n[..., 1] > -0.72), 2.6)
    # The plate stands out of the face. Its side shows along its lower edge.
    plate = on & ~gloss & view.inside(face)
    n = view.facing(dull, 0.12)
    flat = on & plate & ((n[..., 1] < -0.8) | ~dull) | view.inside(art.disc(*STICK, FOOT_R + 0.6))
    level = art.solid(view.shape(plate)).intersection(box(0, 0, 0.5, 60)).bounds[3]
    middle = pad.centroid
    beneath = [(middle.x, middle.y), (middle.x + 8, level), (1, level)]
    plate, top = (art.whole(Polygon([*lower_edge(view, where, pad), *beneath]).buffer(0)) for where in (plate, flat))

    # Above the level edge of the plate the face turns up. In the narrow gap
    # over a trackpad it turns on to the side and is black again.
    def around(r, turn):
        return middle.x - r * np.sin(np.radians(turn)), middle.y + r * np.cos(np.radians(turn))
    up = Polygon([(1, level - 1), (middle.x, middle.y), around(21.1, 2), around(25.5, 38), (1, 60)])
    return body, edge, face, under, face.intersection(up), plate, top, level


def window(name, res, margin):
    p = art.mesh(MESHES, name)[0]
    return (*(p.min(0)[[0, 2]] - margin), *(p.max(0)[[0, 2]] + margin)), res


def button(name):
    """The outline of a button as far as it stands out of the shell, without
    the tabs that hold it inside."""
    view = View((name, *SHELL), *window(name, art.OUTLINE_FINE, 1))
    return art.smooth(art.solid(view.shape(view.of(name))).convex_hull, 0.35)


def round_button(name):
    x0, y0, x1, y1 = button(name).bounds
    return art.disc((x0 + x1) / 2, (y0 + y1) / 2, (x1 - x0 + y1 - y0) / 4)


def sign(name, on):
    """A sign as far as it shows on its button."""
    view = View((name, on), *window(name, art.SIGN_FINE, 0.2))
    return art.smooth(view.shape(view.of(name)), 0.05, corner=30, reach=0.2, step=0.02)


def ellipse(shape):
    """The ellipse that fits a round part's outline. The trackpads and their
    faces are off it by 0.1 mm at most."""
    ring = art.even(np.array(art.solid(shape).convex_hull.exterior.coords), 0.2)
    (x, z), (a, b), turn = cv2.fitEllipseDirect(ring.astype(np.float32))
    return affinity.rotate(affinity.scale(art.disc(x, z, 1), a / 2, b / 2), turn)


def left_pad():
    """The left trackpad, its face inside the rim, and the cross pressed
    into that."""
    view = View(LEFT_PAD, (-66, -12, -21, 33))
    on = view.seen >= 0

    pad = ellipse(view.shape(on))
    face = ellipse(view.shape(on & (view.normal[view.seen][..., 1] < -0.85)))
    # The cross lies a tenth of a millimeter deeper than the dish around it.
    # How deep the dish is without it can be told between the arms.
    x, z, y = view.depth()
    x, z = x - face.centroid.x, z - face.centroid.y
    far = np.hypot(x, z)
    between = on & (far > 7.5) & (far < 18) & (np.abs(np.degrees(np.arctan2(z, x)) % 90 - 45) < 20)
    bowl = np.stack(np.broadcast_arrays(1.0, x, z, far ** 2, far ** 4), -1)
    deeper = y - bowl @ np.linalg.lstsq(bowl[between], y[between], rcond=None)[0]
    within = on & (far < 18.5)
    cross = within & (deeper > 0.05)
    # Its floor is measured against what lies around each spot, in three
    # rounds, and the middle of its sloping side is a quarter of a millimeter
    # outside of the floor.
    for _ in range(3):
        floor, ground = (cv2.GaussianBlur(np.where(part, deeper, 0), (0, 0), 2 * view.res)
                         / np.maximum(cv2.GaussianBlur(part.astype(float), (0, 0), 2 * view.res), 1e-4)
                         for part in (within & cross, within & ~cross))
        cross = view.inside(art.solid(view.shape(within & (deeper > ground + 0.8 * (floor - ground)))))
    return pad, face, art.smooth(art.solid(view.shape(cross)), 0.7, corner=180).buffer(0.25)


def shoulder(name, project, sigma):
    points, faces = art.mesh(MESHES, name)
    if name == "L1":
        # The bumper hangs on a flat bar that runs to the middle inside the
        # shell. It begins where the block's foot bends.
        x, y, z = points[faces].mean(1).T
        faces = faces[(x < -24.5) & (y > -9.5 + (x + 57) * 11.5 / 32)]
    return art.solid(art.smooth(art.union(project(points), faces), sigma))


def lit(shape, wide):
    """The part of a shape along its upper edge."""
    return shape.difference(affinity.translate(shape, 0, -wide))


def grip_button(body):
    """The left grip button, beside the left grip, and the projection that
    puts it there. It is a wing of the cover on the back: a crease in the
    cover is its inner end, and runs out before it reaches the upper
    edge."""
    points, faces = art.mesh(MESHES, "LeftGrip")
    wing = art.solid(art.union(art.straight(points), faces))
    view = View(("LeftGrip",), (-33.5, -28, -30.2, -1), behind=True)
    side = view.facing(view.seen >= 0, 0.15)[..., 0]
    line = np.stack([view.corner[0] + (np.argmax(side, 1) + 0.5) / view.res,
                     view.corner[1] + (np.arange(view.size[1]) + 0.5) / view.res], 1)
    line = art.soften(line, 20)
    k = 5 * view.res
    line = np.concatenate([[line[0] + (line[0] - line[k // 5]) * 5], line, [line[-1] + (line[-1] - line[-k]) * 3]])
    shape = wing.intersection(Polygon([*line, (-60, line[-1][1]), (-60, -60), (line[0][0], -60)]))
    shape = art.smooth(art.solid(shape).buffer(-4, 64).buffer(4, 64), 0.5)
    middle = shape.envelope.centroid
    shape = affinity.scale(shape, REAR_SCALE, REAR_SCALE, origin=middle)
    # Out to the left until the gap to the grip is right.
    for _ in range(40):
        shape = affinity.translate(shape, (shape.distance(body) - REAR_GAP) / 2)
    at = shape.envelope.centroid
    return shape, lambda p: np.stack([(p[:, 0] - middle.x) * REAR_SCALE + at.x, (p[:, 2] - middle.y) * REAR_SCALE + at.y], 1)


def directions(face):
    """The four directions on the left trackpad, and the borders between
    them. Its middle stays out of them, so a press there is the trackpad's
    own click."""
    middle = face.centroid
    core = affinity.scale(face, CORE, CORE, origin=middle)
    ring = face.difference(core)
    out = {}
    for name, (dx, dz) in (("DPadUp", (0, 1)), ("DPadDown", (0, -1)), ("DPadLeft", (-1, 0)), ("DPadRight", (1, 0))):
        sector = Polygon([(0, 0), ((dx + dz) * 40, (dx + dz) * 40), ((dx - dz) * 40, (dz - dx) * 40)])
        out[name] = ring.intersection(affinity.translate(sector, middle.x, middle.y))
    lines = [LineString([(middle.x - 40, middle.y - s * 40), (middle.x + 40, middle.y + s * 40)]) for s in (1, -1)]
    borders = unary_union([line.buffer(MARK / 2) for line in lines]).intersection(ring)
    return out, unary_union([borders, edging(core, MARK)])


def edging(shape, wide):
    """A line that runs along the edge of a shape."""
    return shape.buffer(wide / 2).difference(shape.buffer(-wide / 2))


def marks(sheet, *shapes):
    """A picture of PadForge's own marks, white, each shape with how strong
    it is, and where the picture stands on the sheet."""
    alpha = np.zeros((sheet.height, sheet.width))
    for shape, strength in shapes:
        covered, at = sheet.cover(shape)
        alpha[at] = np.maximum(alpha[at], covered * strength)
    picture = np.full((sheet.height, sheet.width, 4), 255, np.uint8)
    picture[..., 3] = np.round(alpha * 255)
    return art.crop(picture)


def shaded(sheet, picture, x, y, lines, within):
    """The same marks for a colorway, as a sheet of their own: each line has a
    dark one beside it, as far as that lies `within` a shape. The dark one is
    the trackpad's color, darkened all the way."""
    h, w = picture.shape[:2]
    one = art.Sheet(w, h, (sheet.origin[0] - x, sheet.origin[1] - y), SCALE, COLORS)
    one.paint(box(-200, -200, 200, 200), (255, 255, 255), lambda *_: picture[..., 3] / 255)
    one.paint(lines.buffer(BESIDE).difference(lines).intersection(within), art.Tone("touchpad", -1), lambda *_: DARK)
    return one


def cap(sheet, x, y):
    """The stick from above: the knurled rubber ring and the dished cap."""
    sheet.part(art.disc(x, y, CAP_R), RUBBER)
    ticks = [LineString([(x + c * 7.2, y + s * 7.2), (x + c * 8.2, y + s * 8.2)]).buffer(0.12, cap_style=2)
             for c, s in ((np.cos(a), np.sin(a)) for a in np.arange(72) * np.pi / 36)]
    sheet.paint(unary_union(ticks), KNURL)
    sheet.part(art.disc(x, y, DISH_R), DISH, ink=art.drawn("sticks", art.INK, -0.5))


def places(sheet, front, body, bumper, trigger, grip, from_behind):
    """Which place of the front each pixel shows. The left half is mirrored,
    but a front picture runs on, so the right side has views of its own."""
    line, parts = art.LINE / 2, []
    for names, side, seen in ((("Shoulder-Left-Trigger", "L1"), lambda shape: shape, lambda project: project),
                              (("Shoulder-Right-Trigger", "R1"), art.flip, art.flipped)):
        parts += [(front, name, seen(project), "front", side(shape).buffer(line))
                  for name, shape, project in zip((*names, None), (trigger, bumper, grip), (TRIGGER, BUMPER, from_behind))]
    return art.where_on(sheet, [*parts, (front, None, art.straight, "front", body.buffer(line))])


def build(out_dir):
    """Draw the base and every press picture, and return where each of them
    stands on the base."""
    pad, face, cross = left_pad()
    body, edge, gloss, gloss_under, gloss_up, plate, plate_top, level = shell(pad)
    bumper = shoulder("L1", BUMPER, 0.4)
    trigger = shoulder("Shoulder-Left-Trigger", TRIGGER, 0.5)
    grip, from_behind = grip_button(body)
    back, steam = button("Back"), round_button("Special")
    letter = {name: round_button(name) for name in LETTERS}

    left, low, _, _ = unary_union([body, grip]).buffer(art.LINE / 2).bounds
    high = trigger.buffer(art.LINE / 2).bounds[3]
    half, above = (int(np.ceil(v * SCALE)) + MARGIN for v in (-left, high))
    height = above + int(np.ceil(-low * SCALE)) + MARGIN
    sheet = art.Sheet(2 * half, height, (half, above), SCALE, COLORS)

    inside = sheet.part(trigger, TRIGGER_FRONT)
    sheet.paint(lit(trigger, 1.9).intersection(inside), TRIGGER_TOP)
    inside = sheet.part(bumper, BUMPER_FRONT)
    sheet.paint(lit(bumper, 1.6).intersection(inside), BUMPER_TOP)
    inside = sheet.part(body, BODY)
    sheet.paint(edge.intersection(inside), EDGE)
    for shape, tone in ((gloss, FACE), (gloss_up, FACE_TOP), (gloss_under.intersection(gloss), FACE_EDGE),
                        (plate, PLATE_SIDE), (plate_top, PLATE)):
        sheet.paint(shape.intersection(inside), tone)
    sheet.paint(box(pad.centroid.x + 8, level - art.THIN, 1, level), PLATE_EDGE)
    sheet.part(pad, PAD_RIM)
    sheet.paint(face, PAD)
    sheet.paint(lit(face, 1.3), PAD_SHADE)
    sheet.part(back, SMALL)
    sheet.part(steam, GUIDE)
    sheet.part(grip, GRIP)
    sheet.mirror()

    sheet.paint(cross.buffer(0.15), CROSS_EDGE)
    sheet.paint(cross.buffer(-0.15), CROSS)
    sheet.paint(art.disc(*STICK, FOOT_R), CONE_LINE)
    sheet.paint(art.disc(*STICK, FOOT_R - 0.2), CONE)
    sheet.part(art.disc(*STICK, WELL_R), art.WELL)
    for name, color in LETTERS.items():
        sheet.part(letter[name], BUTTON)
        sheet.paint(sign(name + "-Symbol", name), art.drawn(SIGNS[name], color))
    sheet.paint(sign("SteamLogo", "Special"), LOGO)
    sheet.paint(sign("BackIcon", "Back"), ARROW)
    sheet.paint(sign("StartIcon", "Start"), ARROW)
    art.write(os.path.join(out_dir, "SC_base.png"), sheet.image())

    front = art.front_of(MESHES)
    pictures = {"SC_base": (sheet, places(sheet, front, body, bumper, trigger, grip, from_behind), None)}
    results = []

    def put(name, kind, picture, x, y):
        file = f"SC_{name}.png"
        art.write(os.path.join(out_dir, file), picture)
        h, w = picture.shape[:2]
        results.append((file, name, kind, x, y, w, h))

    def pair(left_name, right_name, kind, picture, x, y):
        """A picture on the left and its mirror image on the right."""
        put(left_name, kind, picture, x, y)
        put(right_name, kind, picture[:, ::-1], sheet.width - x - picture.shape[1], y)

    def press(shape, *before):
        """The press picture of a part: all that shows of it beside the
        parts before it, with its outline."""
        shape = shape.buffer(art.LINE / 2)
        for other in before:
            shape = shape.difference(other.buffer(art.LINE / 2 - UNDER))
        return sheet.press(art.solid(shape))

    pair("LeftTrigger", "RightTrigger", "Trigger", *press(trigger, bumper, body))
    pair("LeftShoulder", "RightShoulder", "Button", *press(bumper, body))
    for name, part in (("ButtonA", "B1"), ("ButtonB", "B2"), ("ButtonX", "B3"), ("ButtonY", "B4")):
        put(name, "Button", *press(letter[part]))
    pair("ButtonBack", "ButtonStart", "Button", *press(back))
    put("ButtonGuide", "Button", *press(steam))

    # The stick at rest stands over its well. It moves, so it is a picture
    # of its own.
    stick = art.Sheet(sheet.width, sheet.height, sheet.origin, SCALE, COLORS)
    cap(stick, *STICK)
    stick, x, y = stick.cut()
    put("LeftThumbRing", "StickRing", stick.image(), x, y)
    everywhere = box(-half, -height, half, height)
    pictures["SC_LeftThumbRing"] = stick, art.where_on(stick, [(front, None, art.straight, "front", everywhere)]), None
    put("LeftThumbButton", "StickClick", *press(art.disc(*STICK, DISH_R)))

    # A finger is read on a trackpad's face, and a press lights its rim too.
    pair("LeftTouchpadClick", "RightTouchpadClick", "Button", *press(pad))
    field, x, y = sheet.press(face)
    h, w = field.shape[:2]
    results.append(("", "LeftTouchpad", "Touchpad", x, y, w, h))
    results.append(("", "RightTouchpad", "Touchpad", sheet.width - x - w, y, w, h))

    # Each direction's picture is as large as the face, so all four stand
    # where the trackpad does.
    zones, borders = directions(face)
    lines = marks(sheet, (borders, 0.22))
    put("LeftPadZones", "Decal", *lines)
    marked = shaded(sheet, *lines, borders, face)
    pictures["SC_LeftPadZones"] = marked, art.where_on(marked, [(front, None, art.straight, "front", everywhere)]), None
    for name, zone in zones.items():
        part, left, top = sheet.press(zone)
        picture = np.zeros((h, w, 4), np.uint8)
        picture[top - y:top - y + part.shape[0], left - x:left - x + part.shape[1]] = part
        put(name, "Button", picture, x, y)

    # The second stick is as large as the real one and stands in the middle
    # of the right trackpad's face.
    def second(r):
        return art.disc(-face.centroid.x, face.centroid.y, r)
    edges = [edging(second(r), MARK) for r in (CAP_R, DISH_R)]
    lines = marks(sheet, (second(CAP_R), 0.06), *((edge, 0.24) for edge in edges))
    put("RightThumbRing", "StickRing", *lines)
    marked = shaded(sheet, *lines, unary_union(edges), second(CAP_R))
    pictures["SC_RightThumbRing"] = marked, art.where_on(marked, [(front, None, art.straight, "front", everywhere)]), None
    put("RightThumbButton", "StickClick", *press(second(DISH_R)))

    pair("LeftGripZone", "RightGripZone", "Decal", *marks(sheet, (edging(grip.buffer(-0.93), art.THIN), 0.18)))
    pair("LeftGrip", "RightGrip", "Button", *press(grip))
    art.keep(out_dir, pictures, COLORS)
    return {"base_width": sheet.width, "base_height": sheet.height, "results": results, "round_pads": True}
