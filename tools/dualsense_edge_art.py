"""Draw the DualSense Edge's 2D art from its own shapes.

PadForge has a 3D model of this controller, so every outline of the picture
is taken from those meshes (3DModels/DualSenseEdge) and painted in flat tones
with the means of flat_art.py. Nothing is traced from a photo.

Views. Everything on the front and L1 and R1 are drawn straight on, as they
stand in the maker's own picture of the front. From there L2 and R2 are out
of sight, so they are raised over L1 and R1, and the more the further back
they lie.

Colors. Each surface is a paint of the region that the model's atlas gives
it, so the picture follows every colorway. The lamps, the holes and the back
buttons, which are steel on every DualSense Edge, keep their colors.

Signs. The letters, the arrows, the signs beside the buttons and the pattern
of the touchpad are printed on the model in one picture (Decal.png). They are
read from there as outlines, in the place that the mesh gives them.

The Fn buttons stand where they are, below the sticks. Their name is on their
underside on the real controller, and here it stands on their front.

The back buttons LB and RB are the levers, one of the two kinds that come
with the controller. They stand beside the grips at their own height, in the
outline they have from behind, turned over so the left one stands on the
left. Their names are the signs beside them on the controller's back, larger.

tools/overlay_positions.py imports this and writes DualSenseEdgeLayout from
what build() returns. Rerunning rewrites every DualSense_* file of the folder.
"""
import os
import sys

import cv2
import numpy as np
from scipy.sparse import coo_matrix
from scipy.sparse.csgraph import connected_components
from shapely import affinity, maximum_inscribed_circle
from shapely.geometry import LineString, box
from shapely.ops import unary_union

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import flat_art as art  # noqa: E402
from flat_art import Tone  # noqa: E402

MESHES = os.path.join(art.MODELS, "DualSenseEdge", "Edge")
REGIONS = os.path.join(art.MODELS, "DualSenseEdge", "Shell", "Regions.png")

SCALE = 8.0                     # canvas pixels per millimeter
MARGIN = 6                      # empty pixels around the picture
LINE, THIN = art.LINE / 2, art.THIN / 2     # how far an outline and a seam reach to either side

# L2 and R2 move up by the first number for each millimeter they lie further
# back than the second.
TRIGGER = (0.30, -10.0)

# The sticks stand on whole pixels, so one press picture fits both.
STICKS = ((-205 / SCALE, 0.0), (205 / SCALE, 0.0))
CAP_R, TOP_R, SLOPE_R, DISH_R = 8.73, 7.5, 5.9, 5.34    # a stick's cap, its flat ring, the slope into the dish, the dish
HOLE_R, MODULE_R, CREST_R = 8.72, 10.62, 11.46      # the hole in a stick's module, the module, the crest around it
GROOVES = (9.42, 10.08)         # the steps in the module
SKIRT_R, NECK_R = 8.2, 4.5      # the dome under the cap and the stem on it
SPEAKER = ((0, 12.2), (2.9, 12.2), (5.8, 12.2), (1.45, 9.6), (4.35, 9.6))      # the loudspeaker's holes on the right half
SPEAKER_R = 1.08
JACK, PLUG = (0, -15.5, 5.56, 2.26), (0, -15.3, 2.9, 0.9)   # the opening for the headphones, and the hole in it

LIP = 3.0                       # the lower edge of the front, where it turns under
RIM = 0.62                      # the clear rim around a key of the d-pad
BEVEL, HAIR = 0.42, 0.14        # how far inside a key's edge the light catches it, and that line's width
BUTTON_R = 5.33                 # the opening a letter button stands in
SLOT = 0.34                     # the gap around Create, Options and the mute button
LOGO_GAP = 0.4                  # the gap around the cut-out logo
LIGHT_OVER = 0.13               # how far the light lies over the lines beside it, which the real one does not have

# The model has the logo a tenth larger and the arrows a tenth smaller than
# they are on the real controller, measured against its sticks and buttons.
LOGO_SIZE, ARROW_SIZE = 0.9, 1.12

REAR_SCALE = 1.12               # the back buttons beside the grips
REAR_GAP = 4.2                  # between a back button and the grip
REAR_NAME = 4.0                 # height of their names
REAR_BOLD = 0.07                # their strokes' added weight
FN_NAME = 2.9                   # height of the name on an Fn button

# Where the pattern of the touchpad, the signs over Create and Options and the
# crossed-out microphone are printed, as boxes of the front.
PATTERN = (-32.2, 17.5, 32.2, 49.2)
MENU, MARK = ((-42, 43.5, -35, 48), (35, 43.5, 42, 48)), (-3, -13.5, 3, -10.5)

# The plain colors of the parts, as they are on the real controller. A tone
# of the picture is a step away from one of them.
COLORS = {"shell": (250, 254, 255), "back": (255, 255, 255), "grips": (255, 255, 255), "middle": (40, 40, 40),
          "buttons": (40, 40, 40), "dpad": (40, 40, 40), "sticks": (41, 42, 46), "bumpers": (36, 37, 41),
          "triggers": (36, 37, 41), "touchpad": (40, 40, 40), "small": (249, 253, 255), "guide": (52, 52, 57),
          "mute": (80, 83, 88), "signs": (114, 116, 123), "letterA": (156, 158, 168), "letterB": (156, 158, 168),
          "letterX": (156, 158, 168), "letterY": (156, 158, 168), "arrows": (156, 158, 168), "mark": (80, 84, 92)}

# A paint for a part that differs from the rest of its region. In a colorway
# it is the region's, like everything else there.
COVER = (19, 20, 23)            # the glossy front between the sticks, darker than the rest of the black parts
SATIN = (37, 37, 37)            # an Fn button
PRINT = (140, 148, 158)         # the signs over Create and Options
CLEAR = (88, 92, 94)            # the clear rim around a black key, which lets the light in

# What is no surface of the controller, or has one color on every one.
LAMP = (24, 82, 242)            # the light bar in the blue it starts with
PLAYER = (226, 230, 236)        # the lamp at the touchpad's lower edge
STEEL = (62, 63, 67)            # a back button
STEEL_LIGHT = (84, 86, 91)      # where it bends toward the light
STEEL_EDGE = (116, 118, 124)    # and its edge


# ----------------------------------------------------------------------
#  The front as it is seen
# ----------------------------------------------------------------------

class Front:
    """What a viewer sees straight from the front: for each pixel of a raster
    the part, the region, how far back it lies and the direction the surface
    faces. The left half is measured and the right one is its mirror
    image."""
    PARTS = ("MainBody", "FrontCover", "Touchpad", "Transparent", "LeftFnButton")

    def __init__(self):
        atlas = cv2.imread(REGIONS, cv2.IMREAD_UNCHANGED)
        points, faces, region, part, count = [], [], [], [], 0
        for i, name in enumerate(self.PARTS):
            p, f, uv = art.corners(MESHES, name)
            t = p[f]
            near = t[:, :, 0].min(1) < 0
            if name == "Transparent":
                # The left light strip. The clear caps of the keys are drawn
                # around the keys.
                near &= (t[:, :, 0].min(1) > -35) & (t[:, :, 2].max(1) > 15.7)
            at = (uv[near].mean(1) * atlas.shape[::-1]).astype(int)
            region.append(atlas[at[:, 1].clip(0, atlas.shape[0] - 1), at[:, 0].clip(0, atlas.shape[1] - 1)])
            points.append(p)
            faces.append(f[near] + count)
            part.append(np.full(near.sum(), i))
            count += len(p)
        points, faces, region, part = map(np.concatenate, (points, faces, region, part))
        self.corner, size = np.array([-82.0, -56.0]), (82 * art.FINE, 110 * art.FINE)
        seen = art.nearest(art.straight(points), points[:, 1], faces, self.corner, size)
        there = seen >= 0
        whole = lambda left, x=1: np.hstack([left, left[:, ::-1] * x])
        self.there = whole(there)
        self.x, self.y, self.z = (whole(n, x) for n, x in zip(
            np.moveaxis(art.facing(seen, art.normals(points, faces), there, 0.5), 2, 0), (-1, 1, 1)))
        self.region, self.part = (whole(np.where(there, v[seen], -1)) for v in (region.astype(int), part))
        self.deep = whole(np.where(there, points[faces].mean(1)[seen, 1], np.inf))
        rows, columns = np.indices(self.there.shape) / art.FINE + self.corner[::-1, None, None]
        self.left, self.high = columns < 0, rows

    def on(self, part, region=None):
        """Where a part is seen, or what a region takes of it."""
        where = self.part == self.PARTS.index(part)
        return where if region is None else where & (self.region == art.REGIONS.index(region))

    def field(self, where, sigma):
        """The largest piece of an area, its holes filled, in calm lines."""
        return art.solid(art.smooth(art.solid(art.trace(where.astype(np.uint8), self.corner, art.FINE)), sigma))

    def tint(self, where, inside, sigma):
        """The part of a shape that an area covers. Outside of the shape the
        area goes on, so only its edge within the shape is drawn, as one calm
        line."""
        beyond = ~art.stencil(inside.buffer(-0.2), self.corner, where.shape[::-1])
        shape = art.smooth(art.trace((where | beyond).astype(np.uint8), self.corner, art.FINE), sigma, corner=180)
        shape = shape.intersection(inside).buffer(-0.3).buffer(0.3).intersection(inside)
        covered = art.trace(where.astype(np.uint8), self.corner, art.FINE)
        return unary_union([p for p in getattr(shape, "geoms", [shape]) if p.intersection(covered).area > 0.5 * p.area])


def printed(name, within=None, project=art.straight, res=64):
    """What Decal.png puts on a part, as it is seen: the picture with its
    alpha, row 0 the lowest, and the corner it begins at. `within` is a box of
    the front, (x0, z0, x1, z1), that holds what is asked for."""
    points, faces, uv = art.corners(MESHES, name)
    if within:
        x0, z0, x1, z1 = within
        x, _, z = points[faces].mean(1).T
        some = (x > x0) & (x < x1) & (z > z0) & (z < z1)
        faces, uv = faces[some], uv[some]
    flat = project(points)
    corner = flat[faces].min((0, 1)) - 0.2
    size = np.ceil((flat[faces].max((0, 1)) + 0.2 - corner) * res).astype(int)
    seen = art.nearest(flat, points[:, 1], faces, corner, size, res)
    at = np.argwhere(seen >= 0)
    t = seen[at[:, 0], at[:, 1]]
    p = (flat[faces[t]] - corner) * res
    a, b, d = p[:, 1] - p[:, 0], p[:, 2] - p[:, 0], at[:, ::-1] + 0.5 - p[:, 0]
    area = a[:, 0] * b[:, 1] - b[:, 0] * a[:, 1]
    v, w = (d[:, 0] * b[:, 1] - b[:, 0] * d[:, 1]) / area, (a[:, 0] * d[:, 1] - d[:, 0] * a[:, 1]) / area
    place = uv[t, 0] * (1 - v - w)[:, None] + uv[t, 1] * v[:, None] + uv[t, 2] * w[:, None]
    picture = cv2.imread(os.path.join(MESHES, "Decal.png"), cv2.IMREAD_UNCHANGED)
    spot = np.full((2, size[1], size[0]), -1, np.float32)
    spot[:, at[:, 0], at[:, 1]] = (place * picture.shape[1::-1] - 0.5).T
    return cv2.remap(picture, spot[0], spot[1], cv2.INTER_LINEAR, borderValue=0), corner


def prints(name, within=None, project=art.straight, res=64):
    """The signs on a part, as a list of outlines."""
    picture, corner = printed(name, within, project, res)
    shape = art.trace((picture[..., 3] > 127).astype(np.uint8), corner, res)
    shape = art.smooth(shape, 0.03, corner=30, reach=0.2, step=0.02)
    return list(getattr(shape, "geoms", [shape]))


def ridges(name, res=art.SIGN_FINE):
    """The three-rayed ridges on the rim of a stick. They are lighter than
    the ground between them."""
    picture, corner = printed(name, res=res)
    tone, there = picture[..., :3].astype(np.float32).mean(2), picture[..., 3] > 250
    share = cv2.GaussianBlur(there.astype(np.float32), (0, 0), 30)
    ground = cv2.GaussianBlur(np.where(there, tone, 0), (0, 0), 30) / np.maximum(share, 1e-3)
    shape = art.trace((there & (tone > ground + 4)).astype(np.uint8), corner, res)
    return unary_union([p for p in getattr(shape, "geoms", [shape]) if p.area > 0.03])


def name_on_the_back(x0, z0, x1, z1):
    """What is printed in a box of the back, seen from behind."""
    points, faces = art.mesh(MESHES, "Decal-Back")
    flat = art.straight(points) * [-1, 1]
    x, z = flat[faces].mean(1).T
    faces = faces[(x > x0) & (x < x1) & (z > z0) & (z < z1)]
    own, faces = np.unique(faces, return_inverse=True)
    return art.smooth(art.union(flat[own], faces.reshape(-1, 3), art.SIGN_FINE), 0.02, corner=30, reach=0.1, step=0.02)


# ----------------------------------------------------------------------
#  Parts
# ----------------------------------------------------------------------

def ring(x, y, r, width):
    return art.disc(x, y, r + width / 2).difference(art.disc(x, y, r - width / 2))


def capsule(x, y, width, height):
    """A slot with round ends."""
    half = (width - height) / 2
    return LineString([(x - half, y), (x + half, y)]).buffer(height / 2, 64)


def shoulder(name, rise=0.0, front=0.0):
    """L1 or L2. A raised one is carried down to where it stands from straight
    in front, so its foot goes in behind what is before it."""
    points, faces = art.mesh(MESHES, name)
    steps = [art.union(art.lifted(k, front)(points), faces) for k in np.linspace(0, rise, 10 if rise else 1)]
    return art.solid(art.smooth(unary_union(steps).buffer(0.2).buffer(-0.2), 0.4))


def facing(name, project, test, sigma, blur=0.1, depth=1, res=art.FINE):
    """The parts of a mesh's picture whose surface faces a way, as `test`
    tells from the direction. `depth` is -1 for a part seen from behind."""
    points, faces = art.mesh(MESHES, name)
    flat = project(points)
    corner = flat.min(0) - 1
    size = tuple(np.ceil((flat.max(0) + 1 - corner) * res).astype(int))
    seen = art.nearest(flat, depth * points[:, 1], faces, corner, size, res)
    n = art.facing(seen, art.normals(points, faces), seen >= 0, blur, res)
    return art.smooth(art.trace(((seen >= 0) & test(*np.moveaxis(n, 2, 0))).astype(np.uint8), corner, res), sigma)


def grown(at, size):
    """Seen straight from the front, and `size` times as large around the
    point `at`."""
    return lambda p: np.stack([(p[:, 0] - at[0]) * size + at[0], (p[:, 2] - at[1]) * size + at[1]], 1)


def strokes():
    """The strokes of the PS button, which is cut out as the logo. They stand
    on a plate, and the walls around them face aside."""
    points, faces = art.mesh(MESHES, "Special")
    faces = faces[art.normals(points, faces)[:, 1] < -0.9]
    weld = np.unique(np.round(points, 3), axis=0, return_inverse=True)[1].reshape(-1)
    t = weld[faces]
    a, b = t[:, [0, 1]].ravel(), t[:, [1, 2]].ravel()
    links = coo_matrix((np.ones(len(a)), (a, b)), shape=(weld.max() + 1,) * 2)
    piece = connected_components(links, directed=False)[1][t[:, 0]]
    shapes = [art.smooth(art.union(art.straight(points), faces[piece == i]), 0.06) for i in np.unique(piece)]
    plate = max(shapes, key=lambda s: art.solid(s).area)
    return unary_union([s for s in shapes if s is not plate and s.area > 0.5])


def rear_button(body):
    """The left lever beside the left grip, where the bend of its blade turns
    to the light, its edge, and the projection that puts it there. It shows
    the face one touches, so the nearest points are the hindmost."""
    shape = art.outline(MESHES, "LeftBackButton", sigma=0.4)
    bend = art.solid(facing("LeftBackButton", art.straight, lambda x, y, z: (x > 0.12) & (x < 0.62), 0.6, 0.5, -1))
    edge = facing("LeftBackButton", art.straight, lambda x, y, z: (y < 0.7) & (z > 0.1), 0.15, 0.06, -1)
    middle, x = shape.envelope.centroid, 0.0

    def beside(part):
        return affinity.translate(affinity.scale(part, REAR_SCALE, REAR_SCALE, origin=middle), x)
    while beside(shape).distance(body) < REAR_GAP:
        x -= 0.02 + 0.5 * (REAR_GAP - beside(shape).distance(body))
    return beside(shape), beside(bend), beside(edge)


def from_below(p):
    """Seen from below, the front toward the top of the picture."""
    return np.stack([p[:, 0], -p[:, 1]], 1)


class Shapes:
    """The outlines of the controller. What the right half has too is the
    mirror image."""

    def __init__(self):
        view = Front()
        shell, back, grips = (view.on("MainBody", region) for region in ("shell", "back", "grips"))
        # Behind the black frame the top of the rear shell shows as a narrow
        # strip.
        top = (view.high > 45) & (view.deep > -12)
        self.wing = view.field(shell & view.left & ~top, 0.8)
        self.strip = view.field((shell | back) & view.left & top, 0.3).buffer(0.25)
        self.grip = view.field(grips & view.left, 0.8)
        self.fn = view.field(view.on("LeftFnButton") & view.left, 0.2)
        self.pad = view.field(view.on("Touchpad"), 0.5)
        self.face = view.field(view.on("Touchpad") & (view.z < 0.45), 0.5)
        self.cover = view.field(view.on("FrontCover") | view.on("LeftFnButton"), 0.5)
        # Behind an Fn button the lower edge goes straight on.
        edge = self.fn.bounds[0] - 0.8
        middle = view.field(view.there & ~shell & ~back & ~grips, 0.5)
        low = middle.intersection(LineString([(edge, -60), (edge, 0)])).bounds[1]
        self.middle = middle.difference(box(edge, -60, -edge, low)).union(box(edge, low, -edge, low + 2))
        # The seam around the cover, without the lower edge, where the outline
        # runs.
        self.seam = LineString(self.cover.exterior.coords).buffer(THIN).difference(box(edge, -60, -edge, low + 0.8))
        self.body = art.solid(unary_union([self.middle, art.both(self.wing), art.both(self.grip)]).buffer(0.3).buffer(-0.3))
        self.bumper, self.trigger = shoulder("L1"), shoulder("Shoulder-Left-Trigger", *TRIGGER)
        self.rear, self.bend, self.rear_edge = rear_button(self.body)
        # What the shell and the touchpad leave of a light strip.
        self.lamp = view.field(view.on("Transparent") & view.left, 0.2)

        # Where a surface turns to the light or away from it.
        self.shades = [view.tint(shell & (0.86 * view.x + 0.5 * view.z < -limit), self.wing.buffer(-LINE), 4.0) for limit in (0.64, 0.82)]
        self.grip_shade = view.tint(grips & (view.x > 0.55), self.grip.buffer(-LINE), 1.5)
        self.bumper_top = facing("L1", art.straight, lambda x, y, z: z > 0.45, 0.3)
        self.grooves = facing("LeftFnButton", art.straight, lambda x, y, z: z < -0.25, 0.08, 0.06, res=40)

        # The controls on the front.
        self.keys = {n: art.outline(MESHES, n, sigma=0.2) for n in ("DPadUp", "DPadDown", "DPadLeft", "DPadRight")}
        self.buttons = {n: art.outline(MESHES, n) for n in ("B1", "B2", "B3", "B4")}
        self.small = {n: art.outline(MESHES, n) for n in ("Back", "Start", "MuteButton")}
        # The smaller logo stands in the middle when it shrinks toward this
        # point. The gaps between its strokes are closed in its outline.
        logo = strokes()
        middle = logo.envelope.centroid
        self.logo_at = (middle.x * LOGO_SIZE / (LOGO_SIZE - 1), middle.y)
        self.logo = affinity.scale(logo, LOGO_SIZE, LOGO_SIZE, origin=self.logo_at)
        self.logo_lies = art.solid(self.logo.buffer(0.6).buffer(-0.6))

        # The signs, by the region that colors them. The lamp at the lower
        # edge of the touchpad stands in the same picture.
        pattern = prints("Decal", PATTERN)
        self.player = next(s for s in pattern if abs(s.centroid.x) < 1 and s.centroid.y < 19.6)
        self.pattern = unary_union([s for s in pattern if s is not self.player])
        decal = lambda *within: unary_union(prints("Decal", within))
        self.signs = {letter: decal(*self.buttons[n].buffer(0.5).bounds) for n, letter in
                      (("B1", "letterA"), ("B2", "letterB"), ("B3", "letterX"), ("B4", "letterY"))}
        arrows = [decal(*key.bounds) for key in self.keys.values()]
        self.arrows = [(a.envelope.centroid.coords[0], affinity.scale(a, ARROW_SIZE, ARROW_SIZE)) for a in arrows]
        self.signs["arrows"] = unary_union([a for _, a in self.arrows])
        self.signs["mark"] = decal(*MARK)
        self.menu = unary_union([decal(*at) for at in MENU])


# ----------------------------------------------------------------------
#  The picture
# ----------------------------------------------------------------------

def black(step=0.0):
    """The glossy front between the sticks."""
    return Tone("middle", step, COVER)


def paint_halves(sheet, s):
    """What the right half has as the mirror image of the left one."""
    inside = sheet.part(s.bumper, Tone("bumpers", -0.2))
    sheet.paint(s.bumper_top.intersection(inside), Tone("bumpers", 0.05))
    sheet.part(s.strip, Tone("shell", -0.06), art.THIN)
    inside = sheet.part(s.middle, black())
    glossy = s.cover.intersection(inside)
    px, pz = STICKS[0]
    sheet.paint(glossy.difference(affinity.translate(s.middle, 0, LIP)), black(-0.2))
    sheet.paint(art.disc(px, pz + 1.9, CREST_R + 1.6).intersection(glossy), black(0.09))
    sheet.paint(s.seam.intersection(inside), black(-0.45))
    inside = sheet.part(s.grip, Tone("grips", -0.1))
    sheet.paint(s.grip_shade.intersection(inside), Tone("grips", -0.18))

    sheet.paint(s.lamp.buffer(LINE), black(art.INK_STEP))
    inside = sheet.part(s.wing, Tone("shell"))
    for shade, step in zip(s.shades, (-0.06, -0.12)):
        sheet.paint(shade.intersection(inside), Tone("shell", step))
    # Where a white shell meets the black middle, the line is the middle's.
    seam = s.wing.buffer(LINE).difference(s.wing.buffer(-LINE)).intersection(s.body.buffer(-LINE))
    sheet.paint(seam, black(art.INK_STEP))

    inside = sheet.part(s.pad, Tone("touchpad", -0.35))
    sheet.paint(s.face.intersection(inside), Tone("touchpad"))
    # Along the upper edge of the face the light catches the bend.
    upper = LineString(s.face.exterior.coords).buffer(HAIR / 2).intersection(box(-60, 45, 60, 60))
    sheet.paint(upper.intersection(inside.buffer(-0.2)), Tone("touchpad", 0.2))
    sheet.paint(s.lamp.buffer(LIGHT_OVER), LAMP)

    # The stick's module, with its steps, and the dome in its hole.
    sheet.paint(art.disc(px, pz, CREST_R), black(0.05))
    sheet.paint(ring(px, pz, CREST_R, 0.14), black(0.3))
    sheet.part(art.disc(px, pz, MODULE_R), black(-0.12), art.THIN)
    for r in GROOVES:
        sheet.paint(ring(px, pz, r, 0.12), black(0.14))
    sheet.paint(art.disc(px, pz, HOLE_R), art.WELL)
    sheet.paint(art.disc(px, pz, SKIRT_R), Tone("sticks", -0.55))
    sheet.paint(art.disc(px, pz, NECK_R), Tone("sticks", -0.72))

    for x, z in SPEAKER:
        sheet.paint(art.disc(-x, z, SPEAKER_R), art.WELL)
    sheet.paint(capsule(*JACK).buffer(0.2), black(0.12))
    sheet.paint(capsule(*JACK), black(-0.4))
    sheet.paint(capsule(*PLUG), art.WELL)
    sheet.part(s.fn, Tone("middle", 0.0, SATIN))

    inside = sheet.part(s.rear, STEEL)
    sheet.paint(s.bend.intersection(inside), STEEL_LIGHT)
    sheet.paint(s.rear_edge.intersection(inside), STEEL_EDGE)


def paint_key(sheet, shape, hole, region):
    """A black key in the clear rim around it."""
    sheet.part(hole, art.drawn(region, art.lift(CLEAR), -0.42), art.THIN, Tone(region, -0.62))
    sheet.part(shape, Tone(region), art.THIN)
    sheet.paint(shape.buffer(-BEVEL).difference(shape.buffer(-BEVEL - HAIR)), Tone(region, 0.2))


def opening(shape):
    """The round hole a letter button stands in."""
    middle = shape.envelope.centroid
    return art.disc(middle.x, middle.y, BUTTON_R)


def paint_front(sheet, s):
    """What differs between the left and the right half: the controls and
    the signs."""
    middle = s.fn.envelope.centroid
    for side, k in (("Left", 1), ("Right", -1)):
        name = art.place(unary_union(prints("Decal-Fn-" + side, project=from_below)), k * middle.x, middle.y - 0.1, FN_NAME)
        lines = affinity.scale(s.grooves.intersection(s.fn.buffer(-LINE - 0.25)), k, 1, origin=(0, 0))
        sheet.paint(lines.difference(name.envelope.buffer(0.45)), Tone("middle", -0.4, SATIN))
        # A light and a dark tone of the button itself, so the name can be
        # read in every colorway.
        sheet.paint(name.buffer(0.18), Tone("middle", -0.4, SATIN))
        sheet.paint(name, Tone("middle", 0.5, SATIN))
    for shape in s.keys.values():
        sheet.paint(shape.buffer(RIM + THIN), Tone("dpad", -0.62))
    for shape in s.keys.values():
        paint_key(sheet, shape, shape.buffer(RIM), "dpad")
    for shape in s.buttons.values():
        paint_key(sheet, shape, opening(shape), "buttons")
    for n in ("Back", "Start"):
        sheet.paint(s.small[n].buffer(SLOT), art.INK)
        sheet.paint(s.small[n], Tone("small"))
    sheet.paint(s.small["MuteButton"].buffer(SLOT), black(art.INK_STEP))
    sheet.paint(s.small["MuteButton"], Tone("mute"))
    sheet.paint(s.logo_lies.buffer(LOGO_GAP), black(art.INK_STEP))
    sheet.paint(s.logo_lies, black(-0.55))
    sheet.paint(s.logo, Tone("guide", 0.1))

    # The pattern is fine relief on the real touchpad, so it is laid on
    # thinly, and the thinner the lower it stands.
    sheet.paint(s.pattern, Tone("signs", 0.15), lambda x, z: np.clip(0.18 + 0.68 * (z - 18) / 30, 0, 1))
    sheet.paint(s.player.buffer(0.1), PLAYER)
    sheet.paint(s.menu, Tone("signs", 0.0, PRINT))
    for region, shape in s.signs.items():
        sheet.paint(shape, Tone(region))
    for at, within in ((s.rear, (22, -4.5, 27.5, -1)), (art.flip(s.rear), (-28, -4.5, -22, -1))):
        # A name stands where the lever is the widest.
        middle = maximum_inscribed_circle(at).coords[0]
        sheet.paint(art.place(name_on_the_back(*within).buffer(REAR_BOLD), *middle, REAR_NAME), art.SIGN)


def cap(sheet, x, y, name):
    """A stick from above: the rubber ring with its ridges and the dish in
    it."""
    sheet.part(art.disc(x, y, CAP_R), Tone("sticks", -0.14))
    sheet.paint(art.disc(x, y, TOP_R), Tone("sticks", 0.06))
    rim = art.mesh(MESHES, "Joystick-" + name)[0][:, [0, 2]]
    middle = (rim.min(0) + rim.max(0)) / 2
    fine = affinity.translate(ridges("Decal-Joystick-" + name), x - middle[0], y - middle[1])
    sheet.paint(fine.difference(art.disc(x, y, SLOPE_R)), Tone("sticks", 0.14))
    sheet.paint(art.disc(x, y, SLOPE_R), Tone("sticks", -0.2))
    sheet.paint(art.disc(x, y, DISH_R), Tone("sticks"))


def largest_box(shape):
    """The largest box of a shape's own proportions, about its middle, that
    the shape holds."""
    x0, y0, x1, y1 = shape.bounds
    x, y = (x0 + x1) / 2, (y0 + y1) / 2
    return next(b for k in np.arange(1, 0, -0.005) for b in [affinity.scale(box(x0, y0, x1, y1), k, k, origin=(x, y))] if shape.contains(b))


def build(out_dir):
    """Draw the base and every other picture, and return where each of them
    stands on the base."""
    s = Shapes()
    left, low, _, _ = unary_union([s.body, s.rear]).buffer(LINE).bounds
    high = s.trigger.buffer(LINE).bounds[3]
    half, above = (int(np.ceil(v * SCALE)) + MARGIN for v in (-left, high))
    height = above + int(np.ceil(-low * SCALE)) + MARGIN

    def sheet_of():
        return art.Sheet(2 * half, height, (half, above), SCALE, COLORS)

    sheet = sheet_of()
    paint_halves(sheet, s)
    sheet.mirror()
    paint_front(sheet, s)
    art.write(os.path.join(out_dir, "DualSense_base.png"), sheet.image())

    # What a colorway can change: the base, and below the triggers at rest
    # and the sticks. The back buttons keep the color of steel.
    front, modules = art.straight, [art.disc(*at, MODULE_R) for at in STICKS]
    parts = [("L1", front, "body", s.bumper), ("R1", front, "body", art.flip(s.bumper)),
             ("MainBody", front, "body", s.body.union(art.both(s.strip))),
             ("FrontCover", front, "body", s.cover), ("Touchpad", front, "body", s.pad),
             ("StickHousingL", front, "sticks", modules[0]), ("StickHousingR", front, "sticks", modules[1]),
             ("LeftFnButton", front, "sticks", s.fn), ("RightFnButton", front, "sticks", art.flip(s.fn)),
             *((n, front, "clear" if n == "MuteButton" else "body", shape)
               for n, shape in {**s.keys, **s.buttons, **s.small}.items()),
             ("Special", grown(s.logo_at, LOGO_SIZE), "body", s.logo_lies)]
    printed_on = unary_union([*s.keys.values(), *map(opening, s.buttons.values()), *(box(*at) for at in (PATTERN, *MENU, MARK))])
    looks = {}

    def keep(name, drawn, parts, signs=()):
        """A picture that goes along with the colorway."""
        at = lambda these: art.where_on(drawn, [(MESHES, *part) for part in these]) if these else None
        looks["DualSense_" + name] = drawn, at(parts), at(signs)

    keep("base", sheet, parts, [("Decal", front, "signs", printed_on),
                                *(("Decal", grown(at, ARROW_SIZE), "signs", arrow.buffer(0.3)) for at, arrow in s.arrows)])

    results = []

    def put(name, target, kind, picture, x, y, drawn=True):
        """A picture of the folder. One that the program draws by itself has
        a place alone."""
        file, (h, w) = f"DualSense_{name}.png", picture.shape[:2]
        art.write(os.path.join(out_dir, file), picture)
        results.append((file if drawn else "", target, kind, x, y, w, h))

    def rest(name, target, kind, drawn, x, y, *part):
        """A part at rest in a picture of its own, and what it shows of the
        model."""
        put(name, target, kind, drawn.image(), x, y)
        keep(name, drawn, [part])

    # The triggers at rest stand behind everything, in a picture of their
    # own. Most of each is out of sight. A press picture covers what shows.
    seen = s.trigger.buffer(LINE).difference(s.bumper.buffer(LINE)).difference(s.body.buffer(LINE))
    pressed, x, y = sheet.press(art.solid(seen))
    both = sheet_of()
    both.part(s.trigger, Tone("triggers", -0.08))
    both.mirror()
    behind = art.lifted(*TRIGGER)
    put("L2-Active", "LeftTrigger", "Trigger", pressed, x, y)
    rest("L2", "LeftTriggerBase", "TriggerBase", *both.cut(0, half), "Shoulder-Left-Trigger", behind, "body", s.trigger)
    put("R2-Active", "RightTrigger", "Trigger", pressed[:, ::-1], sheet.width - x - pressed.shape[1], y)
    rest("R2", "RightTriggerBase", "TriggerBase", *both.cut(half), "Shoulder-Right-Trigger", behind, "body", art.flip(s.trigger))

    for name, target, n in (("Cross", "ButtonA", "B1"), ("Circle", "ButtonB", "B2"), ("Square", "ButtonX", "B3"), ("Triangle", "ButtonY", "B4")):
        put(name, target, "Button", *sheet.press(opening(s.buttons[n]).buffer(THIN)))
    for name in ("Up", "Down", "Left", "Right"):
        put("D-PAD_" + name, "DPad" + name, "Button", *sheet.press(s.keys["DPad" + name].buffer(RIM + THIN)))

    def pair(names, targets, shape):
        """The press pictures of a part on the left and of its mirror image
        on the right."""
        for name, target, at in zip(names, targets, (shape, art.flip(shape))):
            put(name, target, "Button", *sheet.press(at))

    pair(("L1-Active", "R1-Active"), ("LeftShoulder", "RightShoulder"), art.solid(s.bumper.buffer(LINE).difference(s.body.buffer(LINE))))
    for name, target, shape in (("Create", "ButtonBack", s.small["Back"].buffer(SLOT)), ("Option", "ButtonStart", s.small["Start"].buffer(SLOT)),
                                ("Home", "ButtonGuide", s.logo_lies.buffer(LOGO_GAP)), ("Mute", "ButtonMute", s.small["MuteButton"].buffer(SLOT))):
        put(name + "_Button", target, "Button", *sheet.press(shape))

    # The sticks at rest stand over their wells. They move, so they are
    # pictures of their own.
    for side, at in zip(("Left", "Right"), STICKS):
        stick = sheet_of()
        cap(stick, *at, side + "-Ring")
        rest(side + "AnalogStick", side + "ThumbRing", "StickRing", *stick.cut(), "Joystick-" + side + "-Ring", front, "sticks", art.disc(*at, CAP_R))
    for side, at in zip(("Left", "Right"), STICKS):
        put("AnalogStick_Click", side + "ThumbButton", "StickClick", *sheet.press(art.disc(*at, CAP_R + LINE)))

    put("Touchpad_Click", "TouchpadClick", "Button", *sheet.press(s.pad.buffer(LINE)), drawn=False)
    # A finger's place runs over the largest upright field of the touchpad.
    x0, y0, x1, y1 = largest_box(s.face.buffer(-1)).bounds
    results.append(("", "Touchpad", "Touchpad", round(half + x0 * SCALE), round(above - y1 * SCALE), round((x1 - x0) * SCALE), round((y1 - y0) * SCALE)))
    pair(("LB_Button", "RB_Button"), ("LeftPaddle", "RightPaddle"), s.rear.buffer(LINE))
    pair(("LFn_Button", "RFn_Button"), ("LeftFunction", "RightFunction"), s.fn.buffer(LINE))

    # PadForge lays the light bar's color over the blue with this. It reaches
    # half a pixel further, so none of the blue shows at the edges.
    lit = sheet_of()
    lit.paint(art.both(s.lamp.buffer(LIGHT_OVER + 0.5 / SCALE)), (255, 255, 255))
    one, x, y = lit.cut()
    art.write(os.path.join(out_dir, "DualSense_Lightbar.png"), one.image())
    x0, y0, x1, y1 = s.player.buffer(0.1).bounds
    print(f"  light bar {x}, {y}, {one.width}, {one.height}, lamp {half + x0 * SCALE:.1f}, {above - y1 * SCALE:.1f}, "
          f"{(x1 - x0) * SCALE:.1f}, {(y1 - y0) * SCALE:.1f}")
    art.keep(out_dir, looks, COLORS)
    return {"base_width": sheet.width, "base_height": sheet.height, "results": results}
