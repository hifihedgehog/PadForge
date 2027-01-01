"""Draw the 2026 Steam Controller's 2D art from its own shapes.

The pack the other controllers' art comes from (AL2009man's
Gamepad-Asset-Pack) has no 2026 Steam Controller. PadForge's 3D model of it
is Valve's own CAD, so every outline of the picture is taken from those
meshes (3DModels/SteamController2) and painted in flat tones with the means
of flat_art.py. Nothing is traced from a photo.

Views. The body and everything on its front are drawn straight on, as in
Valve's own front view. From there a bumper shows a sliver and a trigger
nothing, so these two have projections of their own that raise them over
the upper edge.

Tones. The shell's light edge and the recessed deck around the trackpads are
read off the direction the surface faces. The line between the deck and the
rest is the crease Valve's own drawing shows.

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
from shapely.geometry import LineString, Polygon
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
    """L4 and L5, beside the left grip."""
    out = {}
    for name, apart in (("L4", REAR_APART), ("L5", -REAR_APART)):
        shape = art.outline(MESHES, name)
        middle = shape.envelope.centroid
        shape = affinity.scale(shape, REAR_SCALE, REAR_SCALE, origin=middle)
        shape = affinity.translate(shape, 0, apart)
        # Out to the left until the gap to the grip is right.
        while shape.distance(body) < REAR_GAP:
            shape = affinity.translate(shape, -0.02 - 0.5 * max(0, REAR_GAP - shape.distance(body)))
        out[name] = shape
    return out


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
    sheet.part(art.disc(x, y, CAP_R), art.RUBBER)
    ticks = [LineString([(x + c * 6.95, y + s * 6.95), (x + c * 7.95, y + s * 7.95)]).buffer(0.12, cap_style=2)
             for c, s in ((np.cos(a), np.sin(a)) for a in np.arange(72) * np.pi / 36)]
    sheet.paint(unary_union(ticks), art.KNURL)
    sheet.part(art.disc(x, y, DISH_R), art.DISH)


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

    left, low, _, _ = unary_union([body, *rear.values()]).buffer(art.LINE / 2).bounds
    high = trigger.buffer(art.LINE / 2).bounds[3]
    half, above = (int(np.ceil(v * SCALE)) + MARGIN for v in (-left, high))
    height = above + int(np.ceil(-low * SCALE)) + MARGIN
    sheet = art.Sheet(2 * half, height, (half, above), SCALE)

    inside = sheet.part(trigger, art.TRIGGER)
    sheet.paint(trigger_top.intersection(inside), art.TRIGGER_TOP)
    inside = sheet.part(bumper, art.BUMPER)
    sheet.paint(bumper_top.intersection(inside), art.BUMPER_TOP)
    inside = sheet.part(body, art.BODY)
    sheet.paint(edge.intersection(inside), art.EDGE)
    sheet.paint(deck.intersection(inside), art.DECK)
    sheet.paint(art.disc(*STICK, COLLAR_R), art.SEAM)
    sheet.paint(art.disc(*STICK, COLLAR_R - 0.2), art.COLLAR)
    sheet.part(art.disc(*STICK, WELL_R), art.WELL)
    sheet.part(pad, art.PAD_RIM)
    sheet.paint(face, art.PAD)
    for name in ("Back", "Special", "ThreeDots"):
        sheet.part(control[name], art.DULL)
    sheet.paint(art.disc(*LAMP, 0.95), art.INK)
    sheet.paint(art.disc(*LAMP, 0.55), art.LAMP)
    for shape in rear.values():
        sheet.part(shape, art.BUMPER)
    sheet.mirror()

    sheet.part(cross, art.GLOSS)
    for name in ("B1", "B2", "B3", "B4"):
        sheet.part(control[name], art.GLOSS)
    for name in ("B1-Symbol", "B2-Symbol", "B3-Symbol", "B4-Symbol",
                 "BackIcon", "StartIcon", "SpecialIcon", "ThreeDotsIcon"):
        sheet.paint(art.sign(MESHES, name), art.SIGN)
    for name, at in (("L4", rear["L4"]), ("L5", rear["L5"]),
                     ("R4", art.flip(rear["L4"])), ("R5", art.flip(rear["L5"]))):
        middle = at.envelope.centroid
        sheet.paint(art.place(art.sign(MESHES, name + "-Symbol", art.face_on),
                              middle.x, middle.y, REAR_NAME), art.SIGN)
    art.write(os.path.join(out_dir, "SC2_base.png"), sheet.image())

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
            ("Paddle2", "Paddle1", "Button", rear["L4"].buffer(art.LINE / 2)),
            ("Paddle4", "Paddle3", "Button", rear["L5"].buffer(art.LINE / 2))):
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

    # The sticks at rest stand over their wells. They move, so they are
    # pictures of their own.
    stick = art.Sheet(sheet.width, sheet.height, sheet.origin, SCALE)
    cap(stick, *STICK)
    pair("LeftThumbRing", "RightThumbRing", "StickRing", *art.crop(stick.image()))
    pair("LeftThumbButton", "RightThumbButton", "StickClick",
         *sheet.press(art.disc(*STICK, DISH_R + art.LINE / 2)))

    # Where a finger is on a trackpad. The pads are turned, so each has a
    # frame of its own beside the upright box around it.
    for name, shape in (("LeftTouchpad", face), ("RightTouchpad", art.flip(face))):
        click = next(i for i, r in enumerate(results) if r[1] == name + "Click")
        results.insert(click + 1, ("", name, "Touchpad", *results[click][3:7], touch_frame(shape, sheet)))

    return {"base_width": sheet.width, "base_height": sheet.height, "results": results}
