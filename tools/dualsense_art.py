"""Draw the DualSense's 2D art from its own shapes.

PadForge has a 3D model of this controller, so every outline of the picture
is taken from those meshes (3DModels/DualSense/White) and painted in flat
tones with the means of flat_art.py. Nothing is traced from a photo.

Views. Everything on the front is drawn straight on, and so are L1 and R1:
from there their front and the dome over it show above the shells. L2 and R2
lie hidden behind them, so they are raised over L1 and R1, and the more the
further back they lie. The names of the four buttons lie on their tops, which
are not seen from the front.

Light. The bar at both sides of the touchpad runs out around its lower
corners, as the real one does, into the dark strip with the five player
lamps. PadForge lays the bar's color over it with DualSense_Lightbar.png.
That mask runs out a little later than the blue of the picture, so none of
the blue shines through another color.

Signs. The signs of the buttons, the arrows and the crossed-out microphone
are printed on the model with a texture, and their outlines are read from
that. So are the three-rayed ridges on the rims of the sticks. The PS button
is cut out as the logo, and its mesh gives the strokes.

Colorways. Each surface is painted in a tone of the region that the model's
atlas gives it. The four arms of the d-pad and the four buttons are clear
caps over a colored core, which is one region with its cap.

tools/overlay_positions.py imports this and writes DualSenseLayout from what
build() returns. Rerunning rewrites every DualSense_* file but the ones that
end in _WLG.
"""
import os
import sys

import cv2
import numpy as np
from scipy.sparse import coo_matrix
from scipy.sparse.csgraph import connected_components
from shapely import affinity
from shapely.geometry import LineString, Polygon, box
from shapely.ops import unary_union

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import flat_art as art  # noqa: E402
from flat_art import Tone  # noqa: E402
from switch_2_pro_art import some, toned  # noqa: E402

MESHES = os.path.join(art.MODELS, "DualSense", "White")

SCALE = 9.6                     # canvas pixels per millimeter
MARGIN = 6                      # empty pixels around the picture

LINE = art.LINE / 2             # how far an outline reaches to either side
GAP = 0.34                      # the gap around a small button

# L2 and R2 move up by the first number for each millimeter they lie further
# back than the second.
BEHIND = (0.30, -10.0)

# The sticks stand on whole pixels, so that the left and the right one can
# share their press picture.
STICKS = ((-246 / SCALE, -1 / SCALE), (246 / SCALE, -1 / SCALE))
CAP_R, FLAT_R, SLOPE_R, DISH_R = 8.79, 7.4, 5.98, 5.34   # a stick's edge, the flat of its rim, the slope inside that, the dish
RING_R, WELL_R, COLLAR_R = 9.69, 9.05, 11.05    # the ring in the hole, the hole in that, and the flat ring around both
STEM_R = 6.4                    # the dome under the cap
HOLE_R = 0.88                   # a hole of the speaker
LOGO_GAP = 0.4                  # the gap around the cut-out logo

# The model has the logo a tenth larger and the arrows a quarter smaller than
# they are on the real controller, measured against its sticks.
LOGO_SIZE, ARROW_SIZE = 0.9, 1.35

BUTTON_R, FACE_R = 5.05, 4.3    # a button's clear cap and the flat of its top
LAMP_R, LAMP_APART = 0.44, 26 / SCALE   # a player lamp, and the distance between two
TOUCH = (-26, 20.5, 26, 45.5)   # where fingers show on the touchpad
LIGHT_REACH = 2.5               # how much further the mask of the light goes than the blue of the picture
LIGHT_OVER = 0.13               # how far the light lies over the lines beside it, which the real one does not have

# The plain colors of the parts, as they are on the real white controller. A
# tone of the picture is a step away from one of them.
COLORS = {"shell": (251, 255, 255), "back": (255, 255, 255), "middle": (36, 37, 41), "buttons": (249, 253, 255),
          "dpad": (249, 253, 255), "sticks": (45, 47, 52), "bumpers": (46, 47, 52), "triggers": (46, 47, 52),
          "touchpad": (250, 254, 255), "small": (255, 255, 255), "guide": (26, 27, 30), "rings": (24, 25, 28),
          "mute": (80, 83, 88), "signs": (140, 153, 161), "letterA": (138, 141, 150), "letterB": (138, 141, 150),
          "letterX": (138, 141, 150), "letterY": (138, 141, 150), "arrows": (138, 141, 150), "mark": (110, 122, 138)}

# What is no surface of the controller, but a hole or a light.
HOLE = (9, 9, 10)
STRIP = (52, 56, 62)            # the clear strip where no light is in it
BLUE = (24, 82, 242)            # the bar's light before PadForge gives it a color
LAMP_OFF, LAMP_ON = (98, 103, 112), (244, 246, 255)


# ----------------------------------------------------------------------
#  Parts of a mesh
# ----------------------------------------------------------------------

def loose(points, faces):
    """Which loose piece of a mesh each triangle belongs to."""
    weld = np.unique(np.round(points, 3), axis=0, return_inverse=True)[1].reshape(-1)
    t = weld[faces]
    a, b = t[:, [0, 1]].ravel(), t[:, [1, 2]].ravel()
    links = coo_matrix((np.ones(len(a)), (a, b)), shape=(weld.max() + 1,) * 2)
    return np.unique(connected_components(links, directed=False)[1][t[:, 0]], return_inverse=True)[1]


def pieces(folder, name):
    """A part's points and its loose pieces, each a set of triangles, the one
    with the most surface first."""
    points, faces = art.mesh(folder, name)
    piece = loose(points, faces)
    t = points[faces]
    area = np.linalg.norm(np.cross(t[:, 1] - t[:, 0], t[:, 2] - t[:, 0]), axis=1)
    return points, [faces[piece == i] for i in np.argsort(-np.bincount(piece, area))]


def shape_of(points, faces, project=art.straight, sigma=0.25):
    """The outline of a set of triangles with its holes."""
    points, faces = some(points, faces)
    return art.smooth(art.union(project(points), faces), sigma)


def holes(shape):
    return [Polygon(ring) for part in getattr(shape, "geoms", [shape]) for ring in part.interiors]


def nearest_to(shapes, x, z):
    """The one of some shapes that stands at a place."""
    return min(shapes, key=lambda s: np.hypot(s.centroid.x - x, s.centroid.y - z))


def grown(at, size):
    """Seen straight from the front, and `size` times as large around the
    point `at`."""
    return lambda p: np.stack([(p[:, 0] - at[0]) * size + at[0], (p[:, 2] - at[1]) * size + at[1]], 1)


def middle_of(shape):
    x0, y0, x1, y1 = shape.bounds
    return (x0 + x1) / 2, (y0 + y1) / 2


def strokes(folder, name):
    """The strokes of a button that is cut out as a sign. They stand up from
    a plate, and the walls around them face aside."""
    points, faces = art.mesh(folder, name)
    front = faces[art.normals(points, faces)[:, 1] < -0.9]
    piece = loose(points, front)
    shapes = [shape_of(points, front[piece == i], sigma=0.06) for i in range(piece.max() + 1)]
    shapes.sort(key=lambda s: -art.solid(s).area)
    return unary_union([s for s in shapes[1:] if s.area > 0.5])


def printed(folder, name, texture, project=art.straight, within=None, res=art.SIGN_FINE):
    """What a texture prints on a part, as it is seen: the picture with its
    alpha, row 0 the lowest, and the corner it begins at. `within` is the box
    (x0, z0, x1, z1) of the triangles to take."""
    points, faces, uv = art.corners(folder, name)
    if within:
        x0, z0, x1, z1 = within
        t = points[faces]
        keep = ((t[..., 0] > x0) & (t[..., 0] < x1) & (t[..., 2] > z0) & (t[..., 2] < z1)).all(1)
        faces, uv = faces[keep], uv[keep]
    flat = project(points)
    corner = flat[faces].reshape(-1, 2).min(0) - 0.2
    size = tuple(np.ceil((flat[faces].reshape(-1, 2).max(0) + 0.2 - corner) * res).astype(int))
    seen = art.nearest(flat, points[:, 1], faces, corner, size, res)
    rows, columns = np.nonzero(seen >= 0)
    t = seen[rows, columns]
    p, q = flat[faces[t]], np.stack([columns + 0.5, rows + 0.5], 1) / res + corner
    a, b, d = p[:, 1] - p[:, 0], p[:, 2] - p[:, 0], q - p[:, 0]
    area = a[:, 0] * b[:, 1] - b[:, 0] * a[:, 1]
    v, w = (d[:, 0] * b[:, 1] - b[:, 0] * d[:, 1]) / area, (a[:, 0] * d[:, 1] - d[:, 0] * a[:, 1]) / area
    place = uv[t, 0] * (1 - v - w)[:, None] + uv[t, 1] * v[:, None] + uv[t, 2] * w[:, None]
    maps = np.full((*seen.shape, 2), -10, np.float32)
    maps[rows, columns] = place * texture.shape[1::-1] - 0.5
    return cv2.remap(texture, maps[..., 0], maps[..., 1], cv2.INTER_LINEAR), corner


def sign(folder, name, texture, project=art.straight, within=None):
    """A printed sign as a shape, with all its pieces and holes."""
    picture, corner = printed(folder, name, texture, project, within)
    shape = art.trace((picture[..., 3] > 127).astype(np.uint8), corner, art.SIGN_FINE)
    return art.smooth(shape, 0.03, corner=30, reach=0.2, step=0.02)


def upright(shape):
    """A sign that stands even, with its left half on both sides. The
    texture has some of them turned by half a degree."""
    x = (shape.bounds[0] + shape.bounds[2]) / 2
    left = shape.intersection(box(-1000, -1000, x, 1000))
    return unary_union([left, affinity.scale(left, -1, 1, origin=(x, 0))]).buffer(0.01).buffer(-0.01)


def ridges(folder, name, texture):
    """The three-rayed ridges on the rim of a stick. They are lighter than
    the ground between them."""
    picture, corner = printed(folder, name, texture)
    tone, there = picture[..., :3].astype(np.float32).mean(2), picture[..., 3] > 250
    share = cv2.GaussianBlur(there.astype(np.float32), (0, 0), 30)
    ground = cv2.GaussianBlur(np.where(there, tone, 0), (0, 0), 30) / np.maximum(share, 1e-3)
    shape = art.trace((there & (tone > ground + 4)).astype(np.uint8), corner, art.SIGN_FINE)
    return unary_union([p for p in getattr(shape, "geoms", [shape]) if p.area > 0.03])


# ----------------------------------------------------------------------
#  Tones
# ----------------------------------------------------------------------

def raised(points, faces, rise, front, sigma=0.6):
    """A part that is raised over what stands before it (flat_art.lifted). It
    is carried down to where it stands from straight in front, so its lower
    edge goes in behind that."""
    points, faces = some(points, faces)
    steps = [art.union(art.lifted(k, front)(points), faces) for k in np.linspace(0, rise, 12)]
    shape = art.smooth(unary_union(steps).buffer(0.3).buffer(-0.3), sigma)
    return art.solid(shape.buffer(-0.5).buffer(0.5))


def turned(points, faces, project, test, blur=0.5, res=art.FINE):
    """The part of a surface whose direction passes a test, as it is seen.
    `test` takes the three parts of the direction."""
    points, faces = some(points, faces)
    flat = project(points)
    corner = flat.min(0) - 1
    size = tuple(np.ceil((flat.max(0) + 1 - corner) * res).astype(int))
    seen = art.nearest(flat, points[:, 1], faces, corner, size, res)
    n = art.facing(seen, art.normals(points, faces), seen >= 0, blur, res)
    return art.solid(art.trace(((seen >= 0) & test(*np.moveaxis(n, 2, 0))).astype(np.uint8), corner, res))


def capsule(x, z, width, height):
    """A slot with round ends."""
    half = (width - height) / 2
    return LineString([(x - half, z), (x + half, z)]).buffer(height / 2, 32)


# ----------------------------------------------------------------------
#  The picture
# ----------------------------------------------------------------------

class Shapes:
    """The outlines of the controller. What the right half has too is the
    mirror image."""

    def __init__(self, folder=MESHES):
        texture = cv2.imread(os.path.join(folder, "Decal.png"), cv2.IMREAD_UNCHANGED)
        points, body = pieces(folder, "MainBody")
        rear, middle = body[0], body[1]
        left = min(body[2:4], key=lambda f: points[f][..., 0].min())
        self.rear = art.whole(shape_of(points, rear, sigma=0.6))
        self.middle = art.whole(art.solid(shape_of(points, middle, sigma=0.6)))
        plate = shape_of(points, left, sigma=0.3)
        self.shell = art.solid(art.smooth(art.solid(plate), 0.5))
        glass, clear = pieces(folder, "Transparent")
        bar = next(f for f in clear if abs(glass[f][..., 0].mean()) < 1)
        self.bar = art.whole(art.solid(shape_of(glass, bar, sigma=0.4)))
        self.touchpad = art.whole(art.outline(folder, "Touchpad", sigma=0.4))
        self.bumper = art.solid(art.outline(folder, "L1", sigma=0.6).buffer(-0.5).buffer(0.5))
        self.trigger = raised(*art.mesh(folder, "Shoulder-Left-Trigger"), *BEHIND)
        self.controls = {n: art.outline(folder, n, sigma=0.12) for n in ("Back", "Start", "MuteButton")}
        self.arms = {n: art.outline(folder, n, sigma=0.3) for n in ("DPadUp", "DPadDown", "DPadLeft", "DPadRight")}
        self.buttons = {n: art.outline(folder, n).centroid for n in ("B1", "B2", "B3", "B4")}

        # What the parts stand in.
        self.arm_holes = [h for h in holes(plate) if h.area > 50]
        small = [h for h in holes(shape_of(points, middle, sigma=0.06)) if h.area < 60]
        # The holes of the speaker stand at even distances, the lower row
        # between those of the upper one.
        dots = np.array([h.centroid.coords[0] for h in small if h.area < 5])
        apart, (low, high) = np.ptp(dots[:, 0]) / 4, (dots[:, 1].min(), dots[:, 1].max())
        self.speaker = unary_union([art.disc(k * apart, high, HOLE_R) for k in range(-2, 3)]
                                   + [art.disc((k + 0.5) * apart, low, HOLE_R) for k in range(-2, 2)])
        self.microphone = capsule(0, points[body[-1]][..., 2].mean(), 2.4, 0.62)

        # Where a surface turns to the light or away from it.
        def away(limit):
            side = turned(points, left, art.straight, lambda x, y, z: -0.86 * x - 0.5 * z > limit, 1.5)
            return toned(self.shell, side, self.shell.buffer(-0.6), 4.0)
        self.shades = [away(0.64), away(0.82)]
        under = turned(points, middle, art.straight, lambda x, y, z: z < -0.72, 1.2)
        self.lip = toned(self.middle, under, self.middle.buffer(-0.6), 3.0)
        slope = middle[(np.abs(points[middle][..., 0].mean(1) - STICKS[0][0]) < 16) & (np.abs(points[middle][..., 2].mean(1)) < 16)]
        self.hump = turned(points, slope, art.straight, lambda x, y, z: z > 0.28, 0.7)
        over = turned(*art.mesh(folder, "L1"), art.straight, lambda x, y, z: z > 0.55, 0.3)
        self.bumper_top = toned(self.bumper, over, self.bumper.buffer(-0.4), 0.6)

        # The signs, by the region that colors them, and the small surfaces
        # they are printed on. The same mesh holds the words on the back.
        def decal(*within):
            return sign(folder, "Decal", texture, within=within)
        self.signs = {"letterA": upright(decal(44, 5, 56, 16.5)), "letterB": upright(decal(56, 16.5, 67.5, 28)),
                      "letterX": upright(decal(32, 16.5, 44, 28)), "letterY": upright(decal(44, 28, 56, 40)), "mark": decal(-3, -14, 3, -10.5),
                      "signs": unary_union([decal(-42, 43, -35, 48), decal(35, 43, 42, 48)])}
        small = decal(-64, 7, -35, 36).geoms
        self.arrows = [(middle_of(a), affinity.scale(a, ARROW_SIZE, ARROW_SIZE)) for a in small]
        self.signs["arrows"] = unary_union([a for _, a in self.arrows])
        points, faces = art.mesh(folder, "Decal")
        points, faces = some(points, faces[art.normals(points, faces)[:, 1] < -0.5])
        self.signs_lie = art.union(art.straight(points), faces)
        knurl, rim = ridges(folder, "Decal-Joystick-Left-Ring", texture), art.mesh(folder, "Joystick-Left-Ring")[0]
        x, z = (rim[:, [0, 2]].min(0) + rim[:, [0, 2]].max(0)) / 2
        self.knurl = affinity.translate(knurl, -x, -z)
        # The gaps between the strokes of the logo are closed in its outline.
        logo = strokes(folder, "Special")
        self.logo_at = middle_of(logo)
        self.logo = affinity.scale(logo, LOGO_SIZE, LOGO_SIZE)
        self.logo_lies = art.solid(self.logo.buffer(0.6).buffer(-0.6))


def glow(reach):
    """How strong the light bar shines at a point, from 0 to 1. It is at its
    full beside the touchpad and runs out around the lower corners, where
    the strip turns in below it. `reach` is how many millimeters further it
    goes."""
    def strength(x, z):
        t = np.clip((np.abs(x) + z - 38.5 + reach) / 12, 0, 1)
        return t * t * (3 - 2 * t)
    return strength


def cap(sheet, x, z, knurl):
    """A stick from above: the edge that falls off, the flat of the rim, the
    slope into the dish with the ridges over all three, and the dish."""
    inside = sheet.part(art.disc(x, z, CAP_R), Tone("sticks", -0.14))
    for r, step in ((FLAT_R, 0.06), (SLOPE_R, -0.2), (DISH_R, 0)):
        sheet.paint(art.disc(x, z, r), Tone("sticks", step))
    knurl = affinity.translate(knurl, x, z).intersection(inside)
    sheet.paint(knurl.difference(art.disc(x, z, DISH_R + 0.2)), Tone("sticks", 0.15))


def build(out_dir):
    """Draw the base and every other picture, and return where each of them
    stands on the base."""
    s = Shapes()
    shells = (s.shell, art.flip(s.shell))
    bumpers = (s.bumper, art.flip(s.bumper))

    left, low, _, _ = unary_union([s.shell, s.rear]).buffer(LINE).bounds
    high = s.trigger.buffer(LINE).bounds[3]
    half, above = (int(np.ceil(v * SCALE)) + MARGIN for v in (-left, high))
    height = above + int(np.ceil(-low * SCALE)) + MARGIN

    def sheet_of():
        return art.Sheet(2 * half, height, (half, above), SCALE, COLORS)

    sheet = sheet_of()
    # The housing behind, which shows beside the grips and at the corners of
    # the touchpad, L1 and R1 in front of it, and over them the black middle
    # piece and the shells.
    inside = sheet.part(s.rear, Tone("back", -0.14))
    sheet.paint(inside.intersection(box(-99, 20, 99, 99)), Tone("back", -0.05))
    sheet.paint(s.bar.buffer(LINE), Tone("back").outline())
    for bumper, top in zip(bumpers, (s.bumper_top, art.flip(s.bumper_top))):
        inside = sheet.part(bumper, Tone("bumpers", -0.2))
        sheet.paint(top.intersection(inside), Tone("bumpers", 0.05))
    inside = sheet.part(s.middle, Tone("middle"))
    sheet.paint(s.lip.intersection(inside), Tone("middle", -0.11))
    for hump in (s.hump, art.flip(s.hump)):
        sheet.paint(hump.intersection(inside), Tone("middle", 0.05))
    for shell, shades in zip(shells, (s.shades, [art.flip(a) for a in s.shades])):
        inside = sheet.part(shell, Tone("shell"))
        for shade, step in zip(shades, (-0.06, -0.12)):
            sheet.paint(shade.intersection(inside), Tone("shell", step))
        # The gap between a shell and the middle piece is as dark as that.
        sheet.paint(shell.exterior.buffer(LINE).intersection(s.middle.buffer(LINE)), Tone("middle").outline())
    sheet.part(s.touchpad, Tone("touchpad"))

    # The clear strip around the touchpad with the light in it. What is
    # black in it is the gap below the touchpad.
    strip = s.bar.difference(unary_union([s.touchpad, *shells]))
    sheet.paint(strip, HOLE)
    sheet.paint(strip.difference(s.touchpad.buffer(LINE)).difference(s.middle), STRIP)
    light = strip.buffer(LIGHT_OVER)
    sheet.paint(light, BLUE, glow(0))
    lamps = (s.touchpad.bounds[1] + s.bar.bounds[1]) / 2 - 0.1
    for k in range(-2, 3):
        sheet.paint(art.disc(k * LAMP_APART, lamps, LAMP_R), LAMP_OFF if k else LAMP_ON)

    # The middle piece: the wells of the sticks, the speaker, the logo, the
    # mute button and the microphone.
    for x, z in STICKS:
        sheet.paint(art.disc(x, z, COLLAR_R), Tone("middle", -0.1))
        sheet.part(art.disc(x, z, RING_R), Tone("rings"), art.THIN, Tone("middle").outline())
        sheet.paint(art.disc(x, z, WELL_R), HOLE)
        sheet.paint(art.disc(x, z, STEM_R), Tone("sticks", -0.6))
    sheet.paint(s.speaker, HOLE)
    sheet.paint(s.logo_lies.buffer(LOGO_GAP), Tone("middle").outline())
    sheet.paint(s.logo_lies, Tone("middle", -0.55))
    sheet.paint(s.logo, Tone("guide", 0.1))
    sheet.part(s.controls["MuteButton"], Tone("mute"), ink=HOLE)
    sheet.paint(s.microphone, Tone("middle").outline())

    # The d-pad and the buttons. They are clear caps over the color, and the
    # edge of a cap catches the light where that is dark.
    for arm in s.arms.values():
        hole = nearest_to(s.arm_holes, arm.centroid.x, arm.centroid.y)
        for shape, step in ((hole.buffer(0.1), -0.62), (hole.buffer(-0.12), -0.42), (arm.buffer(0.1), -0.1),
                            (arm.buffer(-0.43), 0.2), (arm.buffer(-0.55), 0)):
            sheet.paint(shape, Tone("dpad", step))
    for at in s.buttons.values():
        sheet.part(art.disc(at.x, at.y, BUTTON_R), Tone("buttons", -0.1), GAP, art.INK)
        sheet.paint(art.disc(at.x, at.y, FACE_R), Tone("buttons"))
    for name in ("Back", "Start"):
        sheet.part(s.controls[name], Tone("small"), GAP, art.INK)
    for region, shape in s.signs.items():
        sheet.paint(shape, Tone(region))

    # What a colorway can change: the base, and below the triggers at rest
    # and the sticks.
    looks, results = {}, []

    def places(drawn, parts, atlas="body"):
        return art.where_on(drawn, [(MESHES, mesh, project, atlas, within) for mesh, project, within in parts])

    front = [("MainBody", art.straight, None), ("L1", art.straight, bumpers[0]), ("R1", art.straight, bumpers[1]),
             ("MainBody", art.straight, unary_union([s.middle, *shells])), ("Touchpad", art.straight, s.touchpad),
             ("LeftStickClick", art.straight, art.disc(*STICKS[0], STEM_R)), ("RightStickClick", art.straight, art.disc(*STICKS[1], STEM_R)),
             ("Special", grown(s.logo_at, LOGO_SIZE), s.logo_lies), *((n, art.straight, art.disc(at.x, at.y, BUTTON_R)) for n, at in s.buttons.items()),
             *((n, art.straight, arm) for n, arm in s.arms.items()), *((n, art.straight, s.controls[n]) for n in ("Back", "Start"))]
    art.write(os.path.join(out_dir, "DualSense_base.png"), sheet.image())
    signs = [("Decal", art.straight, s.signs_lie), *(("Decal", grown(at, ARROW_SIZE), arrow.buffer(0.3)) for at, arrow in s.arrows)]
    looks["DualSense_base"] = sheet, places(sheet, front), places(sheet, signs, "signs")

    def put(name, target, kind, picture, x, y):
        file = f"DualSense_{name}.png"
        art.write(os.path.join(out_dir, file), picture)
        h, w = picture.shape[:2]
        results.append((file, target, kind, x, y, w, h))

    def rest(name, target, kind, drawn, x, y, mesh, project, within):
        """A part at rest in a picture of its own, and what it shows of the
        model."""
        put(name, target, kind, drawn.image(), x, y)
        looks["DualSense_" + name] = drawn, places(drawn, [(mesh, project, within)]), None

    # The triggers stand behind everything, in a picture of their own, and
    # most of each is out of sight. A press picture covers its part with the
    # outline, as far as it shows.
    both, triggers = sheet_of(), (s.trigger, art.flip(s.trigger))
    for trigger in triggers:
        both.part(trigger, Tone("triggers", -0.08))
    before = unary_union([*shells, *bumpers, s.rear]).buffer(LINE)
    for side, name, trigger, columns in (("Left", "L2", triggers[0], (0, half)), ("Right", "R2", triggers[1], (half, None))):
        put(name + "-Active", side + "Trigger", "Trigger", *sheet.press(art.solid(trigger.buffer(LINE).difference(before))))
        rest(name, side + "TriggerBase", "TriggerBase", *both.cut(*columns), f"Shoulder-{side}-Trigger", art.lifted(*BEHIND), trigger)

    for name, target, mesh in (("Cross", "ButtonA", "B1"), ("Circle", "ButtonB", "B2"), ("Square", "ButtonX", "B3"), ("Triangle", "ButtonY", "B4")):
        put(name, target, "Button", *sheet.press(art.disc(s.buttons[mesh].x, s.buttons[mesh].y, BUTTON_R + GAP / 2)))
    for way in ("Up", "Down", "Left", "Right"):
        arm = s.arms["DPad" + way]
        put("D-PAD_" + way, "DPad" + way, "Button", *sheet.press(nearest_to(s.arm_holes, arm.centroid.x, arm.centroid.y)))
    for side, name, bumper, shell in zip(("Left", "Right"), ("L1", "R1"), bumpers, shells):
        put(name + "-Active", side + "Shoulder", "Button", *sheet.press(art.solid(bumper.buffer(LINE).difference(shell.buffer(LINE)))))
    for name, target, shape in (("Create_Button", "ButtonBack", s.controls["Back"].buffer(GAP / 2)),
                                ("Option_Button", "ButtonStart", s.controls["Start"].buffer(GAP / 2)),
                                ("Home_Button", "ButtonGuide", s.logo_lies.buffer(LOGO_GAP)),
                                ("Mute_Button", "ButtonMute", s.controls["MuteButton"].buffer(LINE))):
        put(name, target, "Button", *sheet.press(shape))

    # The sticks at rest stand over their wells. They move, so they are
    # pictures of their own.
    for side, at in zip(("Left", "Right"), STICKS):
        stick = sheet_of()
        cap(stick, *at, s.knurl)
        rest(side + "AnalogStick", side + "ThumbRing", "StickRing", *stick.cut(), f"Joystick-{side}-Ring", art.straight, art.disc(*at, CAP_R))
    for side, at in zip(("Left", "Right"), STICKS):
        put("AnalogStick_Click", side + "ThumbButton", "StickClick", *sheet.press(art.disc(*at, CAP_R + LINE)))

    # The program shows the press of the touchpad and the light bar from
    # pictures it knows by their names. Fingers show as dots in the box that
    # lies inside the touchpad's rounded corners.
    pad, x, y = sheet.press(s.touchpad.buffer(LINE))
    art.write(os.path.join(out_dir, "DualSense_Touchpad_Click.png"), pad)
    results.append(("", "TouchpadClick", "Button", x, y, pad.shape[1], pad.shape[0]))
    x0, z0, x1, z1 = TOUCH
    results.append(("", "Touchpad", "Touchpad", int(half + x0 * SCALE), int(above - z1 * SCALE), int((x1 - x0) * SCALE), int((z1 - z0) * SCALE)))
    mask = art.Sheet(sheet.width, sheet.height, sheet.origin, SCALE)
    mask.paint(light, (255, 255, 255), glow(LIGHT_REACH))
    picture, x, y = art.crop(mask.image())
    art.write(os.path.join(out_dir, "DualSense_Lightbar.png"), picture)

    art.keep(out_dir, looks, COLORS)
    print(f"Light bar {x},{y} {picture.shape[1]}x{picture.shape[0]}, lamps {LAMP_APART * SCALE:.0f} apart around {half},{above - lamps * SCALE:.1f}")
    return {"base_width": sheet.width, "base_height": sheet.height, "results": results}


if __name__ == "__main__":
    build(sys.argv[1])
