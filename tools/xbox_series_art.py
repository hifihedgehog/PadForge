"""Draw the Xbox Series X|S controller's 2D art from its own shapes.

Every outline of the picture is taken from the 3D model (3DModels/XboxSeries)
and painted in flat tones with the means of flat_art.py. Nothing is traced
from a photo. What a surface belongs to is asked of the model's atlas, so the
colorways of the 3D model show on this picture too.

Views. The front shell with the sticks, the directional pad and the buttons is
drawn straight on. From there the bumpers show a sliver and the triggers next
to nothing, so what lies behind the shell's upper edge is raised over it, and
the more the further back it lies. That is the view from a little above. The
bumpers and the piece between them stay one sweep that way.

Tones. The light edge of the shell, the dark side of its grips and the tops of
the bumpers are read off the direction the surface faces. A white shell shows
the darker steps and a black one the lighter ones, so a part that stands out
has both.

Signs. The letters are parts of their buttons' meshes. The X of the Xbox
button, the signs on View, Menu and Share and the waves beside the Pair button
are cut out of the model's picture of them, and so are the dots on the
triggers.

Two things differ from the model. They were measured on Microsoft's pictures
of four controllers, with a camera fitted to the seven other controls: the
Share button sits lower on the real one, and the signs on the small buttons
are a little larger and stand upright.

The first look is Robot White. A colorway's file starts from Carbon Black, so
those are the plain colors that go into look.json.

tools/overlay_positions.py imports this and writes XboxSeriesXLayout from what
build() returns. Rerunning rewrites every XBSeries_* file it draws.
"""
import functools
import os
import sys

import cv2
import numpy as np
from scipy.ndimage import distance_transform_edt
from shapely import affinity
from shapely.geometry import LineString, Polygon, box
from shapely.ops import unary_union

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import flat_art as art  # noqa: E402
from switch_2_pro_art import some, toned  # noqa: E402

FAMILY = os.path.join(art.MODELS, "XboxSeries")
MESHES = os.path.join(FAMILY, "Carbon")

SCALE = 9.6                     # canvas pixels per millimeter
MARGIN = 6                      # empty pixels around the picture

# What lies behind the shell's upper edge moves up by the first number for
# each millimeter it lies further back than the second.
RAISED = (0.27, -24.0)

LEFT_STICK, RIGHT_STICK = (-39.62, 21.41), (19.99, -3.04)
CAP_R, KNURL_R, DISH_R = 8.36, 6.72, 5.62       # a stick's cap, the inner end of its knurling, the dish
HOLE_R, RIM_R, FOOT_R = 8.9, 9.9, 13.3          # the opening, the flat ring around it, the foot of the slope
TRIGGER_TURN = 52.8, 0.25       # where a trigger goes in behind its bumper, and how steeply
NECK_R = 4.6                    # the stem in the opening
DPAD = (-20.12, -3.0)
DPAD_R, DPAD_HOLE_R = 11.68, 12.12              # the pad, and the opening it lies in
DPAD_ARM, DPAD_TOP_R = 3.55, 10.75              # half an arm's width, and where the arms bend down to their ends
PAD = "DPadUp", "DPadDown", "DPadLeft", "DPadRight"             # its four meshes
SHARE_DOWN = 1.2                # how much lower the real Share button sits than the model's
SIGN_SIZE, SIGN_BOLD = 1.07, 0.04               # the real signs beside the model's, and the ink around their strokes
SIGN_TURN = {"Back": 1.27, "Start": 0.36}       # the degrees by which the model's lean to the right

# The names of the regions by their numbers in the atlas (shell_kit/families.py).
NAMES = ("none shell back middle buttons dpad sticks bumpers triggers touchpad small guide grips rings "
         "signs letterA letterB letterX letterY mark backsigns arrows mute lightstrip").split()

# The real colors of Carbon Black, which a colorway's file starts from, and of
# Robot White, which the plain files show.
LETTERS = {"letterA": (109, 204, 52), "letterB": (255, 38, 36), "letterX": (0, 142, 228), "letterY": (246, 222, 0)}
CARBON = {"shell": (45, 45, 45), "back": (45, 45, 45), "middle": (45, 45, 45), "buttons": (44, 44, 44),
          "dpad": (45, 45, 45), "sticks": (39, 39, 39), "bumpers": (44, 44, 44), "triggers": (45, 45, 45),
          "small": (36, 36, 36), "guide": (46, 46, 46), "grips": (45, 45, 45), "signs": (146, 150, 150),
          **LETTERS, "mark": (255, 255, 255)}
WHITE = (241, 242, 244)
ROBOT = {**CARBON, **dict.fromkeys(("shell", "back", "middle", "bumpers", "triggers", "small", "grips", "guide"), WHITE),
         "signs": (134, 136, 148), "mark": (38, 38, 36)}
WAVES = (24, 24, 24), (206, 207, 210)           # the sign beside the Pair button, darker than the others on both

OUTLINE, SEAM = art.INK_STEP, -0.45     # the line around a part, and one inside it, on the surface they belong to
LIT, SHADE = 0.06, -0.08        # where a surface turns to the light, and away from it


# ----------------------------------------------------------------------
#  Parts of the model
# ----------------------------------------------------------------------

@functools.lru_cache(None)
def atlas(name):
    """One of the atlas' maps of regions."""
    return cv2.imread(os.path.join(FAMILY, "Shell", name + ".png"), cv2.IMREAD_UNCHANGED)


@functools.lru_cache(None)
def fields(name):
    """A part's points and triangles, and the region each triangle shows."""
    points, faces, uv = art.corners(MESHES, name)
    regions = atlas("Regions")
    at = np.clip((uv.mean(1) * regions.shape[::-1]).astype(int), 0, np.array(regions.shape[::-1]) - 1)
    return points, faces, np.array(NAMES)[regions[at[:, 1], at[:, 0]]]


def letter(name):
    """The letter on a button, a block of its own in the button's mesh."""
    points, faces, region = fields(name)
    points, faces = some(points, faces[region != "buttons"])
    return art.smooth(art.union(art.straight(points), faces, art.SIGN_FINE), 0.03, corner=30, reach=0.2, step=0.02)


def cut(name, project, region, count=lambda middle: True):
    """The signs of one region that a part of the model shows, cut out of the
    model's picture of them. `count` tells by the middles of its triangles
    which of them matter."""
    points, faces, uv = art.corners(MESHES, name)
    own = np.broadcast_to(count(points[faces].mean(1)), len(faces))
    faces, uv = faces[own], uv[own]
    picture = cv2.imread(os.path.join(MESHES, "Decal.png"), cv2.IMREAD_UNCHANGED)[..., 3]
    picture = np.where(atlas("DecalRegions") == NAMES.index(region), picture, 0).astype(np.uint8)
    flat = project(points)[faces]
    low = flat.reshape(-1, 2).min(0) - 0.3
    size = np.ceil((flat.reshape(-1, 2).max(0) + 0.3 - low) * art.SIGN_FINE).astype(int)
    seen = np.zeros((size[1], size[0]), np.uint8)
    for t, c in zip((flat - low) * art.SIGN_FINE - 0.5, uv * picture.shape[::-1] - 0.5):
        x0, y0 = np.floor(t.min(0)).astype(int)
        x1, y1 = np.ceil(t.max(0)).astype(int) + 1
        (ax, ay), (bx, by) = t[1] - t[0], t[2] - t[0]
        if abs(ax * by - ay * bx) < 1e-6:
            continue
        lead = cv2.getAffineTransform((t - [x0, y0]).astype(np.float32), c.astype(np.float32))
        read = cv2.warpAffine(picture, lead, (int(x1 - x0), int(y1 - y0)), flags=cv2.INTER_LINEAR | cv2.WARP_INVERSE_MAP)
        inside = np.zeros_like(read)
        cv2.fillConvexPoly(inside, np.round((t - [x0, y0]) * 16).astype(np.int32), 255, shift=4)
        seen[y0:y1, x0:x1] = np.maximum(seen[y0:y1, x0:x1], np.minimum(read, inside))
    return art.trace((seen > 127).astype(np.uint8), low, art.SIGN_FINE)


def lower(p):
    """The view of the Share button."""
    return art.straight(p) - [0, SHARE_DOWN]


def waves(p):
    """The raised view of the sign beside the Pair button. What lies further
    back, such as the word on the rear, is moved out of the picture."""
    return np.where(p[:, 1:2] < -12, art.lifted(*RAISED)(p), -1000)


def of_sign(name):
    """The view of the sign on one of the small buttons, upright and at its
    real size."""
    view = lower if name == "Share" else art.straight
    points = view(art.mesh(MESHES, name)[0])
    middle = (points.min(0) + points.max(0)) / 2
    c, s = (SIGN_SIZE * f(np.radians(SIGN_TURN.get(name, 0))) for f in (np.cos, np.sin))
    return lambda p: middle + (view(p) - middle) @ np.array([[c, s], [-s, c]])


# ----------------------------------------------------------------------
#  The shell and what stands over its upper edge
# ----------------------------------------------------------------------

def shell(openings):
    """The body, the front shell on it, and on the left half the edge that
    turns to the light and the one that faces down."""
    corner, size = np.array([-79.0, -54.0]), (int(80 * art.FINE), int(105 * art.FINE))
    points, faces, region = fields("MainBody")
    near = (points[faces][:, :, 0].min(1) < 1) & (region != "middle")
    faces, region = faces[near], region[near]
    normal = art.normals(points, faces)
    seen = art.nearest(art.straight(points), points[:, 1], faces, corner, size)

    def area(where):
        return art.solid(art.trace(where.astype(np.uint8), corner, art.FINE))

    front = (seen >= 0) & (region[seen] == "shell")
    body = art.whole(art.smooth(art.whole(area(seen >= 0)), 1.0))
    face = art.whole(art.smooth(art.whole(area(front)), 1.0))
    skin = front & ~art.stencil(openings.buffer(0.35), corner, size)
    x, y, z = np.moveaxis(art.facing(seen, normal, skin, 1.2), 2, 0)
    light = y + 0.58 + 0.62 * np.maximum(0, z) + 1.5 * np.minimum(0, z + 0.05) > 0
    dark = 0.7 * (x - z) > 0.25
    half = face.intersection(box(-100, -100, 0, 100))
    inside = half.buffer(-0.5).intersection(box(-100, -100, -0.1, 100))
    lit = toned(half, area(light & skin), inside, 2.5)
    under = toned(half, area(dark & skin & (np.arange(size[1])[:, None] < 40 * art.FINE)), inside, 2.5)
    return body, face, lit, under


def shoulder(name):
    """A bumper or a trigger in the raised view. It is carried down to where
    it stands from straight in front, so its ends go in behind the body."""
    points, faces = art.mesh(MESHES, name)
    steps = [art.union(art.lifted(k, RAISED[1])(points), faces) for k in np.linspace(0, RAISED[0], 10)]
    shape = art.smooth(unary_union(steps).buffer(0.2).buffer(-0.2), 0.7)
    return art.solid(shape.buffer(-0.7).buffer(0.7))


def tucked(trigger, z, lean):
    """A trigger whose outer edge turns down at a height and goes in behind
    the bumper there. The model's runs on beside the bumper as a sliver.
    `lean` is how far it still goes out for each millimeter down."""
    x = trigger.intersection(box(-100, z, 100, z + 0.05)).bounds[0]
    beside = Polygon([(x, z), (x - 30 * lean, z - 30), (-100, z - 30), (-100, z)])
    return art.solid(art.smooth(trigger.difference(beside), 0.7))


def turned(name, shape, where, sigma):
    """The part of a bumper or a trigger that faces a certain way in the
    raised view. `where` tells it by the direction."""
    points, faces = art.mesh(MESHES, name)
    flat = art.lifted(*RAISED)(points)
    corner = flat.min(0) - 1
    size = tuple(np.ceil((flat.max(0) + 1 - corner) * art.FINE).astype(int))
    seen = art.nearest(flat, points[:, 1], faces, corner, size)
    x, y, z = np.moveaxis(art.facing(seen, art.normals(points, faces), seen >= 0, 0.4), 2, 0)
    region = art.solid(art.trace(((seen >= 0) & where(x, y, z)).astype(np.uint8), corner, art.FINE))
    return toned(shape, region, shape.buffer(-0.5), sigma)


def plate():
    """The piece between the bumpers and the Pair button on it. The button is
    a loose piece of the same mesh and stands out of it."""
    points, faces, region = fields("MainBody")
    faces = faces[region == "middle"]
    project = art.lifted(*RAISED)
    at = points[faces]
    button = (at[:, :, 0] > -13).all(1) & (at[:, :, 0] < -8.6).all(1) & (at[:, :, 2].max(1) > 48.12)
    shape = art.solid(art.union(*some(project(points), faces)))
    x0, _, x1, high = shape.bounds
    return box(x0, 44, x1, high), art.solid(art.smooth(art.union(*some(project(points), faces[button])), 0.3))


# ----------------------------------------------------------------------
#  The directional pad
# ----------------------------------------------------------------------

def cross():
    """The cross on the directional pad. It stands out of the plane that the
    four fields between its arms lie in."""
    corner, size = np.array([-33.0, -16.0]), (26 * art.OUTLINE_FINE, 26 * art.OUTLINE_FINE)
    points, faces, count = [], [], 0
    for name in PAD:
        p, f = art.mesh(MESHES, name)
        points.append(p)
        faces.append(f + count)
        count += len(p)
    points, faces = np.concatenate(points), np.concatenate(faces)
    flat = art.straight(points)
    seen = art.nearest(flat, points[:, 1], faces, corner, size, art.OUTLINE_FINE)
    at = np.argwhere(seen >= 0)
    t, place = faces[seen[at[:, 0], at[:, 1]]], corner + (at[:, ::-1] + 0.5) / art.OUTLINE_FINE
    # The height of each pixel over the plane of the fields.
    a, b = flat[t[:, 1]] - flat[t[:, 0]], flat[t[:, 2]] - flat[t[:, 0]]
    d = place - flat[t[:, 0]]
    whole = a[:, 0] * b[:, 1] - b[:, 0] * a[:, 1]
    v, w = (d[:, 0] * b[:, 1] - b[:, 0] * d[:, 1]) / whole, (a[:, 0] * d[:, 1] - d[:, 0] * a[:, 1]) / whole
    depth = points[t[:, 0], 1] * (1 - v - w) + points[t[:, 1], 1] * v + points[t[:, 2], 1] * w
    over = -26.755 - 0.067 * (place[:, 1] - DPAD[1]) - depth
    stands = np.zeros(seen.shape, np.uint8)
    stands[at[:, 0], at[:, 1]] = over > 0.1
    return art.solid(art.smooth(art.solid(art.trace(stands, corner, art.OUTLINE_FINE)), 0.12, reach=0.5))


# ----------------------------------------------------------------------
#  The picture
# ----------------------------------------------------------------------

def rim(shape, width):
    """A line of a certain width along a shape's edge."""
    return shape.buffer(width / 2).difference(shape.buffer(-width / 2))


def crescent(x, y, r, way, depth):
    """What is left of a disc when the same one, moved by `depth`, is taken
    away from it. `way` is 1 for the upper edge and -1 for the lower one."""
    return art.disc(x, y, r).difference(art.disc(x, y - way * depth, r))


def draw_pad(sheet):
    """The round directional pad with the cross in its dish. The arms rise
    toward the edge, so each of them takes the light in its own way. Returns
    the cross."""
    x, y = DPAD
    shape = cross()
    sheet.part(art.disc(x, y, DPAD_R), art.Tone("dpad", -0.1))
    sheet.paint(rim(shape, art.LINE), art.Tone("dpad", -0.5))
    inside = shape.buffer(-art.LINE / 2)
    sheet.paint(inside, art.Tone("dpad"))
    middle = box(-DPAD_ARM, -DPAD_ARM, DPAD_ARM, DPAD_ARM)
    for turn, step, end in ((0, -0.07, 0.06), (90, 0.03, 0.0), (180, 0.07, -0.04), (270, -0.03, -0.08)):
        arm = affinity.rotate(box(-DPAD_ARM - 0.3, DPAD_ARM, DPAD_ARM + 0.3, 20), turn, origin=(0, 0))
        arm = affinity.translate(arm.difference(middle), x, y).intersection(inside)
        sheet.paint(arm, art.Tone("dpad", step))
        sheet.paint(arm.difference(art.disc(x, y, DPAD_TOP_R)), art.Tone("dpad", end))
    return shape


def draw_cap(sheet, x, y):
    """A stick from the front: the knurled ring, the smooth one and the dish."""
    sheet.part(art.disc(x, y, CAP_R), art.Tone("sticks", -0.1))
    ticks = []
    for k in range(72):
        for turn in (-1, 1):
            a, b = np.radians(5 * k), np.radians(5 * k + 7 * turn)
            ticks.append(LineString([(x + 6.95 * np.cos(a), y + 6.95 * np.sin(a)), (x + 8.02 * np.cos(b), y + 8.02 * np.sin(b))]))
    sheet.paint(unary_union(ticks).buffer(0.07), art.Tone("sticks", 0.08))
    sheet.paint(art.disc(x, y, KNURL_R + 0.08), art.Tone("sticks", -0.35))
    sheet.paint(art.disc(x, y, KNURL_R - 0.08), art.Tone("sticks", 0.03))
    inside = sheet.part(art.disc(x, y, DISH_R), art.Tone("sticks", -0.08), art.THIN)
    sheet.paint(crescent(x, y, DISH_R - 0.13, -1, 0.9).intersection(inside), art.Tone("sticks", 0.03))


def close(sheet, places, hole):
    """Lets a print run on over a hole that only the model has. Each pixel in
    it takes the place on the atlas of the nearest one that shows the shell.
    A picture of the front runs on under the hole, so there it is the place
    itself."""
    cover, at = sheet.cover(hole)
    inside = np.zeros(places.shape[:2], bool)
    inside[at] = cover > 0
    rows, columns = distance_transform_edt(inside | (places[..., 5] != NAMES.index("shell")), return_distances=False, return_indices=True)
    places[inside] = places[rows[inside], columns[inside]]
    places[inside, 3:5] = art.where_on(sheet, [(art.front_of(MESHES), None, art.straight, "front", hole)])[inside, 3:5]


def mesh(name, project=art.straight, within=None, kind="body"):
    """A part of the model as where_on() takes it."""
    return MESHES, name, project, kind, within


def draw_buttons(sheet, control):
    """The letter buttons, the small ones and the Xbox button with their
    signs. Returns the small ones, each with the view of its sign."""
    small = {n: (of_sign(n), control[n]) for n in ("Back", "Start", "Share") if n in control}
    for name in ("B1", "B2", "B3", "B4"):
        sheet.part(control[name], art.Tone("buttons"))
    for name in small:
        sheet.part(control[name], art.Tone("small"))
    sheet.paint(control["Special"].buffer(art.LINE / 2), art.Tone("shell"))
    sheet.paint(control["Special"], art.Tone("mark"))
    sheet.paint(cut("Decal-Special", art.straight, "guide").intersection(control["Special"]), art.Tone("guide"))
    sheet.paint(rim(control["Special"], art.LINE), art.Tone("shell", OUTLINE))
    for name, region in (("B1", "letterA"), ("B2", "letterB"), ("B3", "letterX"), ("B4", "letterY")):
        sheet.paint(letter(name), art.Tone(region))
    for name, (view, button) in small.items():
        x0, _, x1, _ = button.bounds
        own = cut("Decal", view, "signs", lambda c: (c[:, 1] < -25) & (c[:, 0] > x0) & (c[:, 0] < x1))
        sheet.paint(own.buffer(SIGN_BOLD), art.Tone("signs"))
    return small


def canvas(body, trigger, colors):
    """Makes empty sheets with room for the whole controller, whose middle
    stands between two columns of pixels."""
    left, low, _, _ = body.buffer(art.LINE / 2).bounds
    high = trigger.buffer(art.LINE / 2).bounds[3]
    half, above = (int(np.ceil(v * SCALE)) + MARGIN for v in (-left, high))
    height = above + int(np.ceil(-low * SCALE)) + MARGIN
    return lambda: art.Sheet(2 * half, height, (half, above), SCALE, colors)


def write_all(out_dir, prefix, base, sheet_of, drawn, control, arms, body, bumper, trigger, paint_trigger, view):
    """Write the base and every other picture, and return where each of them
    stands on the base. `base` is the name of the base's file, `drawn` its
    sheet with its places on the model and on the picture of the signs, and
    `arms` the cross of the directional pad. `paint_trigger` paints the left
    trigger at rest onto a sheet, or the right one when it is given flip(),
    and `view` is the one it is seen in."""
    sheet, half = drawn[0], drawn[0].width // 2
    art.write(os.path.join(out_dir, base + ".png"), sheet.image())
    pictures, results = {base: drawn}, []

    def put(name, target, kind, picture, x, y):
        file = f"{prefix}{name}.png"
        art.write(os.path.join(out_dir, file), picture)
        h, w = picture.shape[:2]
        results.append((file, target, kind, x, y, w, h))

    def put_part(name, target, kind, one, x, y, *parts):
        """A part that stands on a picture of its own."""
        put(name, target, kind, one.image(), x, y)
        pictures[prefix + name] = one, art.where_on(one, parts), None

    # Each press picture covers its part with the outline, as far as it shows.
    line = art.LINE / 2
    shown = bumper.buffer(line).difference(body.buffer(line)), \
        trigger.buffer(line).difference(bumper.buffer(line)).difference(body.buffer(line))
    sides = ("Left", lambda s: s), ("Right", art.flip)
    for side_name, side in sides:
        put(f"{side_name}Trigger_Active", f"{side_name}Trigger", "Trigger", *sheet.press(side(art.solid(shown[1]))))

    # The triggers at rest stand behind everything, in pictures of their own.
    rest = sheet_of()
    for _, side in sides:
        paint_trigger(rest, side)
    for side_name, columns in (("Left", (0, half)), ("Right", (half, None))):
        put_part(f"{side_name}Trigger", f"{side_name}TriggerBase", "TriggerBase", *rest.cut(*columns),
                 mesh(f"Shoulder-{side_name}-Trigger", view))

    for name, part in (("A", "B1"), ("B", "B2"), ("X", "B3"), ("Y", "B4")):
        put(f"{name}_Button", f"Button{name}", "Button", *sheet.press(control[part].buffer(line)))
    for side_name, side in sides:
        put(f"{side_name}Bumper_Active", f"{side_name}Shoulder", "Button", *sheet.press(side(art.solid(shown[0]))))
    for name, target, part in (("MenuButton", "ButtonStart", "Start"), ("ViewButton", "ButtonBack", "Back"),
                               ("HomeButton", "ButtonGuide", "Special"), ("ShareButton", "ButtonShare", "Share")):
        if part in control:
            put(name, target, "Button", *sheet.press(control[part].buffer(line)))

    # The sticks move, so each is a picture of its own.
    for name, at in (("Left", LEFT_STICK), ("Right", RIGHT_STICK)):
        stick = sheet_of()
        draw_cap(stick, *at)
        put_part(f"{name}Stick", f"{name}ThumbRing", "StickRing", *stick.cut(), mesh(f"Joystick-{name}-Ring"))
    for name, at in (("Left", LEFT_STICK), ("Right", RIGHT_STICK)):
        put(f"{name}Stick_Click", f"{name}ThumbButton", "StickClick", *sheet.press(art.disc(*at, DISH_R + line)))

    # Each direction is the arm up to the two diagonals through the middle.
    for name, turn in (("Up", 0), ("Down", 180), ("Left", 90), ("Right", 270)):
        sector = affinity.translate(affinity.rotate(Polygon([(0, 0), (30, 30), (-30, 30)]), turn, origin=(0, 0)), *DPAD)
        put(f"D-PAD_{name}", f"DPad{name}", "Button", *sheet.press(arms.buffer(line).intersection(sector)))
    art.keep(out_dir, pictures, CARBON)
    return {"base_width": sheet.width, "base_height": sheet.height, "results": results}


def build(out_dir):
    """Draw the base and every other picture, and return where each of them
    stands on the base."""
    control = {n: art.outline(MESHES, n, lower if n == "Share" else art.straight)
               for n in ("B1", "B2", "B3", "B4", "Back", "Start", "Share", "Special")}
    body, face, lit, under = shell(unary_union([
        art.disc(*LEFT_STICK, 15), art.disc(*RIGHT_STICK, 15), art.disc(*DPAD, 13), *control.values()]))
    bumper, (middle, pair_button) = shoulder("L1"), plate()
    trigger = tucked(shoulder("Shoulder-Left-Trigger"), *TRIGGER_TURN)
    raised = art.lifted(*RAISED)
    sheet_of = canvas(body, trigger, ROBOT)
    sheet = sheet_of()

    # What stands over the shell's upper edge.
    inside = sheet.part(middle, art.Tone("middle", -0.04))
    sheet.paint(box(-30, 48.7, 30, 60).intersection(inside), art.Tone("middle", LIT))
    sheet.part(pair_button, art.Tone("middle", LIT), art.THIN)
    sheet.paint(cut("Decal", waves, "signs", lambda c: (c[:, 1] < -12) & (c[:, 2] > 47)), art.Tone("signs", 0, WAVES[1]))
    top = turned("L1", bumper, lambda x, y, z: y > -0.45, 0.8)
    for side in (lambda s: s, art.flip):
        inside = sheet.part(side(bumper), art.Tone("bumpers", -0.04))
        sheet.paint(side(top).intersection(inside), art.Tone("bumpers", LIT))

    # The body: what shows of its rear, and the front shell.
    inside = sheet.part(body, art.Tone("grips", -0.06))
    edge = np.array(body.exterior.coords)
    tip = abs(edge[np.argmin(edge[:, 1]), 0])
    sheet.paint(box(-tip, -100, tip, 0).intersection(body.buffer(art.LINE / 2)), art.Tone("back", OUTLINE))
    sheet.paint(box(-tip, -100, tip, 0).intersection(inside), art.Tone("back", -0.06))
    sheet.paint(face.intersection(inside), art.Tone("shell"))
    sheet.paint(art.both(lit).intersection(inside), art.Tone("shell", LIT))
    sheet.paint(art.both(under).intersection(inside), art.Tone("shell", SHADE))
    sheet.paint(LineString(face.exterior.coords).buffer(art.THIN / 2).intersection(inside), art.Tone("shell", SEAM))

    # The sticks' wells. The dome that closes one is part of its stick.
    for at in (LEFT_STICK, RIGHT_STICK):
        sheet.paint(art.disc(*at, FOOT_R), art.Tone("shell", -0.03))
        sheet.paint(crescent(*at, FOOT_R, 1, 1.7), art.Tone("shell", LIT))
        sheet.paint(crescent(*at, FOOT_R, -1, 1.7), art.Tone("shell", SHADE))
        sheet.paint(art.disc(*at, RIM_R), art.Tone("shell", -0.2))
        sheet.paint(art.disc(*at, RIM_R - 0.2), art.Tone("shell"))
        sheet.paint(art.disc(*at, HOLE_R + 0.42), art.Tone("shell", OUTLINE))
        sheet.paint(art.disc(*at, HOLE_R), art.Tone("sticks", -0.34))
        sheet.paint(art.disc(*at, NECK_R), art.Tone("sticks", -0.48))
    sheet.paint(art.disc(*DPAD, DPAD_HOLE_R), art.Tone("shell", OUTLINE))
    arms = draw_pad(sheet)
    small = draw_buttons(sheet, control)

    at = art.where_on(sheet, [
        mesh("MainBody", raised, middle), mesh("L1", raised, bumper), mesh("R1", raised, art.flip(bumper)),
        mesh("MainBody", within=body),
        mesh("LeftStickClick", within=art.disc(*LEFT_STICK, HOLE_R)), mesh("RightStickClick", within=art.disc(*RIGHT_STICK, HOLE_R)),
        mesh("Share", lower), *map(mesh, ("B1", "B2", "B3", "B4", "Back", "Start", "Special", *PAD))])
    close(sheet, at, art.outline(MESHES, "Share").buffer(0.6).difference(control["Share"].buffer(art.LINE / 2)))
    signs = art.where_on(sheet, [mesh("Decal", waves, middle, "signs"), mesh("Decal-Special", kind="signs"),
                                 *(mesh("Decal", view, button, "signs") for view, button in small.values())])
    # The picture is that of Robot White, and its plain colors are Carbon's.
    sheet.paints[sheet.paints.index(("signs", 0.0, WAVES[1], None))] = "signs", 0.0, WAVES[0], ("middle", WAVES[1])

    away = turned("Shoulder-Left-Trigger", trigger, lambda x, y, z: x < -0.45, 1.0)
    dots = cut("Decal-Shoulder-Left-Trigger", raised, "triggers")

    def paint_trigger(rest, side):
        inside = rest.part(side(trigger), art.Tone("triggers"))
        rest.paint(side(away).intersection(inside), art.Tone("triggers", SHADE))
        rest.paint(side(dots).intersection(inside), art.Tone("triggers", -0.16))

    return write_all(out_dir, "XBSeries_", "XBSeries_base", sheet_of, (sheet, at, signs), control, arms,
                     body, bumper, trigger, paint_trigger, raised)
