"""Draw the 2026 Steam Controller's 2D art from its own shapes.

PadForge's 3D model of this controller is Valve's own CAD, so every outline
of the picture is taken from those meshes (3DModels/SteamController2) and
painted in flat tones with the means of flat_art.py. Nothing is traced from
a photo.

Views. The body and everything on its front are drawn straight on, as in
Valve's own front view. From there a bumper shows a sliver and a trigger
nothing, so these two have projections of their own that raise them over
the upper edge.

Tones. The shell's light edge and the recessed deck around the trackpads are
read off the direction the surface faces. The line between the deck and the
rest is the crease Valve's own drawing shows.

Colorways. Every surface is painted in a tone of its region, the one the 3D
model gives the part. The model has no atlas: a picture for the front lies on
it by its place, so each pixel keeps which place of the front it shows. The
gaps around the trackpads and the small buttons, the wells of the sticks and
the light belong to no region and stay as they are.

Mirrors. The shell, the sticks, the trackpads, the bumpers, the triggers
and the rear buttons are drawn on the left and mirrored pixel by pixel. The
d-pad, the letters and the printed signs are drawn on top of that.

The rear buttons L4, L5, R4 and R5 stand beside the grips at their own
height, in the outline they have from behind, turned over so the left ones
stand on the left. They are drawn a little larger than they are, and their
names are larger still and face on, so they can be read.

tools/overlay_positions.py imports this and writes SteamController2Layout
from what build() returns. Rerunning rewrites every SC2_* file.
"""
import os
import sys

import numpy as np
from shapely import affinity
from shapely.geometry import LineString, Polygon, box
from shapely.ops import unary_union

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import flat_art as art  # noqa: E402

MESHES = os.path.join(art.MODELS, "SteamController2")

SCALE = 9.6                     # canvas pixels per millimeter
MARGIN = 6                      # empty pixels around the picture

BUMPER = art.lifted(0.22, -21.8)
# The trigger is raised until it stands over the bumper. It is drawn a little
# narrower, so the ends of the bumper show, and turned to follow the corner.
TRIGGER = art.raised(10.2, wide=0.9, turn=5.0, at=(-47.5, -6.0))

STICK = (-23.0, -31.5)          # the left stick's center
CAP_R, DISH_R = 8.65, 6.25      # its rubber ring and the dish inside it
WELL_R, COLLAR_R = 9.47, 10.75  # the well it stands in and the collar around that
LAMP = (0.0, -8.7)              # the light between View and Menu

REAR_SCALE = 1.18               # the rear buttons beside the grips
REAR_GAP = 4.2                  # between a rear button and the grip
REAR_APART = 1.5                # each moves this far off the other, to keep a gap
REAR_NAME = 4.3                 # height of their names

# The real colors of the regions, as the 3D model has them.
BLACK, GRAY, GLOSS, PRINT = (32, 34, 36), (38, 39, 42), (14, 15, 16), (212, 212, 212)
COLORS = {"shell": BLACK, "touchpad": BLACK, "small": BLACK, "guide": BLACK, "bumpers": GRAY, "triggers": GRAY,
          "sticks": (27, 28, 29), "buttons": GLOSS, "dpad": GLOSS, "signs": PRINT, "mark": PRINT,
          "letterA": PRINT, "letterB": PRINT, "letterX": PRINT, "letterY": PRINT}

# What the surfaces are painted in: the region, the tone in the controller's
# own look, and how much lighter or darker than the region a colorway has it.
BODY, EDGE, DECK = art.drawn("shell", art.BODY), art.drawn("shell", art.EDGE, 0.08), art.drawn("shell", art.DECK, -0.1)
SEAM, COLLAR = art.drawn("shell", art.SEAM, -0.3), art.drawn("shell", art.COLLAR, 0.05)
BUMPER_FRONT, BUMPER_TOP = art.drawn("bumpers", art.BUMPER, -0.14), art.drawn("bumpers", art.BUMPER_TOP)
TRIGGER_FRONT, TRIGGER_TOP = art.drawn("triggers", art.TRIGGER, -0.2), art.drawn("triggers", art.TRIGGER_TOP, -0.06)
REAR = art.drawn("bumpers", art.BUMPER)
NAME = art.drawn("signs", art.SIGN, dark=("bumpers", (10, 10, 11)))     # a rear button's name. On a light button it is dark, as on the model
PAD, PAD_RIM = art.drawn("touchpad", art.PAD), art.drawn("touchpad", art.PAD_RIM, 0.08)
SMALL, GUIDE = art.drawn("small", art.DULL), art.drawn("guide", art.DULL)
CROSS, BUTTON = art.drawn("dpad", art.GLOSS), art.drawn("buttons", art.GLOSS)
RUBBER, KNURL, DISH = art.drawn("sticks", art.RUBBER), art.drawn("sticks", art.KNURL, -0.14), art.drawn("sticks", art.DISH, -0.1)
SIGNS = {"B1-Symbol": "letterA", "B2-Symbol": "letterB", "B3-Symbol": "letterX", "B4-Symbol": "letterY", "SpecialIcon": "mark"}


def shell(openings):
    """The body, the part of its left half that faces the side or the top,
    the recessed deck, and the crease that bounds the deck on the left."""
    corner, size = np.array([-82.0, -107.0]), (int(83 * art.FINE), int(113 * art.FINE))
    points, faces = art.mesh(MESHES, "MainBody")
    faces = faces[points[faces][:, :, 0].min(1) < 1]
    normal = art.normals(points, faces)
    seen = art.nearest(art.straight(points), points[:, 1], faces, corner, size)
    body = art.trace((seen >= 0).astype(np.uint8), corner, art.FINE)
    body = art.whole(art.smooth(art.whole(body), 0.7))

    # Only the outer surface counts: the openings show the inside.
    skin = (seen >= 0) & ~art.stencil(openings.buffer(0.35), corner, size)
    # Light falls on the edge from above, so it is as wide at the top, where
    # the shell turns quickly, as at the side. It runs out to a point where
    # the grip turns under.
    n = art.facing(seen, normal, skin, 0.5)
    turned = (n[..., 1] + 0.62 + 0.45 * np.maximum(0, n[..., 2])
              + 1.5 * np.minimum(0, n[..., 2] + 0.05))
    edge = art.solid(art.trace((skin & (turned > 0)).astype(np.uint8), corner, art.FINE))
    edge = art.smooth(edge, 1.0, corner=70)

    # The deck begins where the surface stops facing outward and starts to
    # face in and down.
    n = art.facing(seen, normal, skin, 0.25)
    inward = skin & ((n[..., 0] > 0.03) | ((n[..., 2] < -0.11) & (n[..., 0] > -0.08)))
    inward |= art.stencil(openings.buffer(0.4), corner, size)
    inward = art.solid(art.trace(inward.astype(np.uint8), corner, art.FINE))
    return body, edge, *crease(inward, body)


def crease(inward, body):
    """The deck, bounded by one clean curve: from the stick around the
    trackpad and down into the grip, where the surface turns so gently that
    only the curve's own course says where it goes on."""
    ring = np.array(inward.exterior.coords)[:-1]
    x, z = ring.T
    top = inward.intersection(LineString([(-5, -60), (-5, 0)])).bounds[3]
    # Left of the stick's collar and above the foot of the grip the mesh
    # shows it plainly.
    clear = (x < STICK[0]) & (np.hypot(x - STICK[0], z - STICK[1]) > 12.8) & (z > -78)
    first = int(np.argmax(clear & ~np.roll(clear, 1)))
    run = np.roll(ring, -first, 0)[:int(np.argmin(np.roll(clear, -first)))]
    if run[0, 1] < run[-1, 1]:
        run = run[::-1]
    low = run[run[:, 1] < -55]
    course = np.polynomial.Polynomial.fit(low[:, 1], low[:, 0], 2)
    foot = np.arange(-78, -108, -0.25)
    run = np.concatenate([[[STICK[0], (top + run[0, 1]) / 2]], run, np.stack([course(foot), foot], 1)])
    run = art.soften(art.even(run, 0.05), 1.6 / 0.05)
    run = np.concatenate([[[0, top], [STICK[0] + 8, top]], run])
    left = Polygon([*run, (0, -108)]).buffer(0)
    return art.whole(left).intersection(body), LineString(run)


def shoulder(name, project, limit):
    """A bumper or a trigger, and the part of it that faces up by more than
    `limit`."""
    points, faces = art.mesh(MESHES, name)
    flat = project(points)
    corner = flat.min(0) - 1
    size = tuple(np.ceil((flat.max(0) + 1 - corner) * art.FINE).astype(int))
    seen = art.nearest(flat, points[:, 1], faces, corner, size)
    n = art.facing(seen, art.normals(points, faces), seen >= 0, 0.5)
    top = art.trace(((seen >= 0) & (n[..., 2] > limit)).astype(np.uint8), corner, art.FINE)
    return art.outline(MESHES, name, project, 0.5), art.smooth(art.solid(top), 0.8, corner=70)


def rear_buttons(body):
    """L4 and L5, beside the left grip, each with the projection that puts it
    there."""
    out = {}
    for name, apart in (("L4", REAR_APART), ("L5", -REAR_APART)):
        shape = art.outline(MESHES, name)
        middle = shape.envelope.centroid
        shape = affinity.scale(shape, REAR_SCALE, REAR_SCALE, origin=middle)
        shape = affinity.translate(shape, 0, apart)
        # Out to the left until the gap to the grip is right.
        while shape.distance(body) < REAR_GAP:
            shape = affinity.translate(shape, -0.02 - 0.5 * max(0, REAR_GAP - shape.distance(body)))
        out[name] = shape, moved(middle, shape.envelope.centroid)
    return out


def moved(middle, to):
    """Seen straight from the front, drawn REAR_SCALE times as large and
    moved from one point to another."""
    return lambda p: np.stack([(p[:, 0] - middle.x) * REAR_SCALE + to.x, (p[:, 2] - middle.y) * REAR_SCALE + to.y], 1)


def touch_frame(face, sheet):
    """The smallest rectangle around a trackpad's face, which is the field a
    touch report spans: its middle, width and height on the sheet, and how
    far it is turned clockwise, in degrees."""
    c = np.array(face.minimum_rotated_rectangle.exterior.coords)[:4]
    edges = np.roll(c, -1, 0) - c
    k = int(np.argmax(np.abs(edges[:, 0])))
    wide = edges[k] if edges[k][0] > 0 else -edges[k]
    x, z = c.mean(0)
    size = np.hypot(*wide), np.hypot(*edges[(k + 1) % 4])
    numbers = (sheet.origin[0] + x * SCALE, sheet.origin[1] - z * SCALE, size[0] * SCALE, size[1] * SCALE)
    return *(round(float(v), 1) for v in numbers), round(-float(np.degrees(np.arctan2(wide[1], wide[0]))), 2)


def cap(sheet, x, y):
    """A stick from above: the knurled rubber ring and the dished cap."""
    sheet.part(art.disc(x, y, CAP_R), RUBBER)
    ticks = [LineString([(x + c * 6.95, y + s * 6.95), (x + c * 7.95, y + s * 7.95)]).buffer(0.12, cap_style=2)
             for c, s in ((np.cos(a), np.sin(a)) for a in np.arange(72) * np.pi / 36)]
    sheet.paint(unary_union(ticks), KNURL)
    sheet.part(art.disc(x, y, DISH_R), DISH, ink=art.drawn("sticks", art.INK, -0.5))


def places(sheet, front, body, bumper, trigger, rear):
    """Which place of the front each pixel shows. The left half is mirrored,
    but a front picture runs on, so the right side has views of its own."""
    line, parts = art.LINE / 2, []
    for name, side, seen in (("L1", lambda shape: shape, lambda project: project), ("R1", art.flip, art.flipped)):
        parts.append((front, None, seen(TRIGGER), "front", side(trigger).buffer(line)))
        parts.append((front, name, BUMPER, "front", side(bumper).buffer(line)))
        parts += [(front, None, seen(project), "front", side(shape).buffer(line)) for shape, project in rear.values()]
    return art.where_on(sheet, [*parts, (front, None, art.straight, "front", body.buffer(line))])


def build(out_dir):
    """Draw the base and every press picture, and return where each of them
    stands on the base."""
    control = {name: art.outline(MESHES, name) for name in
               ("Back", "Special", "ThreeDots", "B1", "B2", "B3", "B4")}
    arms = [art.outline(MESHES, n) for n in ("DPadUp", "DPadDown", "DPadLeft", "DPadRight")]
    cross = art.solid(unary_union(arms).buffer(0.3).buffer(-0.3))
    pad, face = art.outline(MESHES, "LeftPadTouch"), art.outline(MESHES, "LeftPadFace", sigma=0.2)
    body, edge, deck, line = shell(unary_union([
        art.disc(*STICK, 11.6), pad, cross, *[control[n] for n in ("Back", "Special", "ThreeDots")]]))
    bumper, bumper_top = shoulder("L1", BUMPER, 0.5)
    trigger, trigger_top = shoulder("Shoulder-Left-Trigger", TRIGGER, 0.1)
    rear = rear_buttons(body)
    behind = {name: shape for name, (shape, _) in rear.items()}

    left, low, _, _ = unary_union([body, *behind.values()]).buffer(art.LINE / 2).bounds
    high = trigger.buffer(art.LINE / 2).bounds[3]
    half, above = (int(np.ceil(v * SCALE)) + MARGIN for v in (-left, high))
    height = above + int(np.ceil(-low * SCALE)) + MARGIN
    sheet = art.Sheet(2 * half, height, (half, above), SCALE, COLORS)

    inside = sheet.part(trigger, TRIGGER_FRONT)
    sheet.paint(trigger_top.intersection(inside), TRIGGER_TOP)
    inside = sheet.part(bumper, BUMPER_FRONT)
    sheet.paint(bumper_top.intersection(inside), BUMPER_TOP)
    inside = sheet.part(body, BODY)
    sheet.paint(edge.intersection(inside), EDGE)
    sheet.paint(deck.intersection(inside), DECK)
    sheet.paint(art.disc(*STICK, COLLAR_R), SEAM)
    sheet.paint(art.disc(*STICK, COLLAR_R - 0.2), COLLAR)
    sheet.part(art.disc(*STICK, WELL_R), art.WELL)
    sheet.part(pad, PAD_RIM, ink=art.INK)
    sheet.paint(face, PAD)
    for name, paint in (("Back", SMALL), ("Special", GUIDE), ("ThreeDots", SMALL)):
        sheet.part(control[name], paint, ink=art.INK)
    sheet.paint(art.disc(*LAMP, 0.95), art.INK)
    sheet.paint(art.disc(*LAMP, 0.55), art.LAMP)
    for shape in behind.values():
        sheet.part(shape, REAR)
    sheet.mirror()

    sheet.part(cross, CROSS)
    for name in ("B1", "B2", "B3", "B4"):
        sheet.part(control[name], BUTTON)
    for name in ("B1-Symbol", "B2-Symbol", "B3-Symbol", "B4-Symbol",
                 "BackIcon", "StartIcon", "SpecialIcon", "ThreeDotsIcon"):
        sheet.paint(art.sign(MESHES, name), art.drawn(SIGNS.get(name, "signs"), art.SIGN))
    for name, at in (("L4", behind["L4"]), ("L5", behind["L5"]),
                     ("R4", art.flip(behind["L4"])), ("R5", art.flip(behind["L5"]))):
        middle = at.envelope.centroid
        sheet.paint(art.place(art.sign(MESHES, name + "-Symbol", art.face_on),
                              middle.x, middle.y, REAR_NAME), NAME)
    art.write(os.path.join(out_dir, "SC2_base.png"), sheet.image())

    # The sticks at rest stand over their wells. They move, so they are
    # pictures of their own.
    stick = art.Sheet(sheet.width, sheet.height, sheet.origin, SCALE, COLORS)
    cap(stick, *STICK)
    stick.mirror()
    caps = {"LeftThumbRing": stick.cut(0, half), "RightThumbRing": stick.cut(half)}

    front, everywhere = art.front_of(MESHES), box(-half, -height, half, height)
    pictures = {"SC2_base": (sheet, places(sheet, front, body, bumper, trigger, rear), None)}
    for name, (one, _, _) in caps.items():
        pictures["SC2_" + name] = one, art.where_on(one, [(front, None, art.straight, "front", everywhere)]), None
    art.keep(out_dir, pictures, COLORS)

    results = []

    def put(name, kind, picture, x, y):
        file = f"SC2_{name}.png"
        art.write(os.path.join(out_dir, file), picture)
        h, w = picture.shape[:2]
        results.append((file, name, kind, x, y, w, h))

    def pair(left_name, right_name, kind, picture, x, y):
        """A picture on the left and its mirror image on the right."""
        put(left_name, kind, picture, x, y)
        put(right_name, kind, picture[:, ::-1], sheet.width - x - picture.shape[1], y)

    # Each press picture covers its part with the outline, as far as it shows.
    seen = {"body": body.buffer(art.LINE / 2), "bumper": bumper.buffer(art.LINE / 2)}
    for left_name, right_name, kind, shape in (
            ("LeftTrigger", "RightTrigger", "Trigger",
             trigger.buffer(art.LINE / 2).difference(seen["bumper"]).difference(seen["body"])),
            ("LeftShoulder", "RightShoulder", "Button", seen["bumper"].difference(seen["body"])),
            ("LeftTouchpadClick", "RightTouchpadClick", "Button", pad.buffer(art.LINE / 2)),
            ("ButtonBack", "ButtonStart", "Button", control["Back"].buffer(art.LINE / 2)),
            ("Paddle2", "Paddle1", "Button", behind["L4"].buffer(art.LINE / 2)),
            ("Paddle4", "Paddle3", "Button", behind["L5"].buffer(art.LINE / 2))):
        pair(left_name, right_name, kind, *sheet.press(art.solid(shape)))

    pressed = {"ButtonGuide": art.whole(control["Special"]), "ButtonQuickAccess": art.whole(control["ThreeDots"]),
               "ButtonA": control["B1"], "ButtonB": control["B2"], "ButtonX": control["B3"], "ButtonY": control["B4"]}
    for name, shape in pressed.items():
        put(name, "Button", *sheet.press(shape.buffer(art.LINE / 2)))

    # The d-pad is one piece. Each direction is the arm up to the two
    # diagonals through the middle.
    middle = cross.envelope.centroid
    for name, (dx, dz) in (("DPadUp", (0, 1)), ("DPadDown", (0, -1)), ("DPadLeft", (-1, 0)), ("DPadRight", (1, 0))):
        reach = [(dx * 40 + dz * 40, dz * 40 + dx * 40), (dx * 40 - dz * 40, dz * 40 - dx * 40)]
        sector = Polygon([(0, 0), *reach])
        sector = affinity.translate(sector, middle.x, middle.y)
        put(name, "Button", *sheet.press(cross.buffer(art.LINE / 2).intersection(sector)))

    for name, (one, x, y) in caps.items():
        put(name, "StickRing", one.image(), x, y)
    pair("LeftThumbButton", "RightThumbButton", "StickClick",
         *sheet.press(art.disc(*STICK, DISH_R + art.LINE / 2)))

    # Where a finger is on a trackpad. The pads are turned, so each has a
    # frame of its own beside the upright box around it.
    for name, shape in (("LeftTouchpad", face), ("RightTouchpad", art.flip(face))):
        click = next(i for i, r in enumerate(results) if r[1] == name + "Click")
        results.insert(click + 1, ("", name, "Touchpad", *results[click][3:7], touch_frame(shape, sheet)))

    return {"base_width": sheet.width, "base_height": sheet.height, "results": results}
