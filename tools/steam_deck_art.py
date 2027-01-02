"""Draw the Steam Deck's 2D art from its own shapes.

The outlines are taken from the meshes of PadForge's 3D model
(3DModels/SteamDeck) and painted in flat tones with the means of flat_art.py.
Nothing is traced from a photo. The model is the first Deck, the one with the
LCD screen, and so is the picture: its sticks stand on light gray domes.

Views. The body and everything on its front are drawn straight on. From there
a bumper shows a sliver and a trigger nothing, so these two are seen a little
from above, which brings them over the upper edge.

The rear buttons L4, L5, R4 and R5 stand beside the grips at their own height,
a little farther apart than they are. Straight from behind they are four equal
squares and the way they bend around the grip does not show, so they are seen
by an eye that stands below them and toward the middle. They are turned over,
so the left ones stand on the left. Their names are three times as large as on
the Deck, so they can be read.

Tones. The shell's light edge, its dark foot and the two faces of a bumper and
of a rear button are read off the direction the surface faces. The grips are
darker than the front, as they are smooth where that is rough.

Colorways. Every surface is painted in a tone of its region, the one the 3D
model gives the part: the grips are the shell, and the dome under a stick is
the stick. The model has no atlas: a picture for the front lies on it by its
place, so each pixel keeps which place of the front it shows. The seams, the
openings, the wells of the sticks and the screen belong to no region and stay
as they are.

Mirrors. The shell, the grips, the sticks, the trackpads, the speaker slots,
the bumpers, the triggers and the rear buttons are drawn on the left and
mirrored pixel by pixel. The screen, the d-pad, the letters, the printed signs
and the two volume buttons, which only the left half has, go on top of that.

The Deck is two and a half times as wide as it is high, so every control is
small in the picture. Its lines are finer than the other pictures' for that
reason.

tools/overlay_positions.py imports this and writes SteamDeckLayout from what
build() returns. Rerunning rewrites every SD_* file.
"""
import os
import sys

import numpy as np
from shapely import affinity
from shapely.geometry import LineString, Polygon, box
from shapely.ops import unary_union

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import flat_art as art  # noqa: E402

MESHES = os.path.join(art.MODELS, "SteamDeck")

SCALE = 6.3                     # canvas pixels per millimeter
MARGIN = 6                      # empty pixels around the picture
LINE = 0.62                     # around every part
THIN = 0.34                     # a seam, or a line inside a part

FRONT = 7.93                    # where the bumpers begin behind the front
BUMPER = art.lifted(0.62, FRONT, 1.3)
TRIGGER = art.lifted(0.72, FRONT, 1.0)

STICK = (-102.83, 34.5)         # the left stick's center
CAP_R, DISH_R = 8.05, 6.12      # its rubber ring and the dish inside it
WELL_R, CREST_R = 8.71, 10.2    # the well it stands in and the crest around that
COLLAR_R = 13.4                 # where the slope below the crest meets the shell
DOME_R = 7.9                    # the light dome at the bottom of the well

WIDE = 2.4                      # how far the shell's long curves are smoothed

# The display, by the Deck's specification: 7 inches at 16:10. The mesh has
# the glass alone.
DISPLAY = (150.77, 94.23)
MICROPHONES = ((-62.0, 53.82), (62.0, 53.82))  # the two holes at the glass's upper edge

BACK = 19.03                    # the depth of the flat back
REAR_EYE = (-35.0, -60.0, 200.0)  # the eye on the rear buttons, and how far off the back
REAR_GAP = 4.4                  # from a rear button to the body and to the other one
REAR_NAME = 6.6                 # height of their names

# View, Menu and STEAM are so fine that a small picture loses them. Their
# strokes are this much wider on either side.
BOLDER = 0.045

# The real colors of the regions, as the 3D model has them.
BLACK, GRAY, KEY, GLOSS, PRINT = (32, 34, 36), (38, 39, 42), (46, 47, 49), (14, 15, 16), (212, 212, 212)
COLORS = {"shell": BLACK, "touchpad": BLACK, "sticks": GRAY, "bumpers": KEY, "triggers": KEY, "small": KEY, "guide": KEY,
          "buttons": GLOSS, "dpad": GLOSS, "signs": PRINT, "letterA": PRINT, "letterB": PRINT, "letterX": PRINT, "letterY": PRINT}

# What the surfaces are painted in: the region, the tone in the Deck's own
# look, and how much lighter or darker than the region a colorway has it.
GLASS = (13, 14, 16)                                        # the screen's bezel
SCREEN = (25, 27, 32)                                       # the display, switched off
BODY, EDGE = art.drawn("shell", art.BODY), art.drawn("shell", art.EDGE, 0.08)
FOOT = art.drawn("shell", (47, 48, 53), -0.1)               # the shell where it turns under
GRIP = art.drawn("shell", (47, 48, 52), -0.05)              # the smooth grips
GRIP_EDGE = art.drawn("shell", (60, 61, 66), 0.03)          # where they turn to the side
GRIP_FOOT = art.drawn("shell", (39, 40, 44), -0.14)         # and where they turn under
SLOPE_LINE, SLOPE = art.drawn("shell", art.SEAM, -0.3), art.drawn("shell", art.DECK, -0.1)
CREST = art.drawn("shell", art.COLLAR, 0.05)
DOME = art.drawn("sticks", (150, 152, 158), -0.1)           # the light plastic under a stick
RUBBER, KNURL, DISH = art.drawn("sticks", art.RUBBER), art.drawn("sticks", art.KNURL, -0.14), art.drawn("sticks", art.DISH, -0.1)
BUMPER_FRONT, BUMPER_TOP = art.drawn("bumpers", art.BUMPER, -0.14), art.drawn("bumpers", art.BUMPER_TOP)
TRIGGER_CREST, TRIGGER_TOP = art.drawn("triggers", art.TRIGGER_TOP, -0.06), art.drawn("triggers", art.TRIGGER, -0.2)
REAR = art.drawn("bumpers", (43, 44, 48), -0.08)            # a rear button's flat half
REAR_SIDE = art.drawn("bumpers", (53, 54, 59))              # and the half that bends around the grip
NAME = art.drawn("signs", art.SIGN, dark=("bumpers", (10, 10, 11)))     # its name. On a light button it is dark, as on the model
PAD, PAD_RIM = art.drawn("touchpad", art.PAD), art.drawn("touchpad", art.PAD_RIM, 0.08)
SMALL, GUIDE, VOLUME = art.drawn("small", art.DULL), art.drawn("guide", art.DULL), art.drawn("small", art.BUMPER_TOP)
CROSS, BUTTON = art.drawn("dpad", art.GLOSS), art.drawn("buttons", art.GLOSS)
SIGNS = {"B1-Symbol": "letterA", "B2-Symbol": "letterB", "B3-Symbol": "letterX", "B4-Symbol": "letterY"}


def shell(openings):
    """The body, the part of it that turns to the top or the side, and the
    part that turns under."""
    corner, size = np.array([-152.0, -61.0]), (int(153 * art.FINE), int(122 * art.FINE))
    points, faces = art.mesh(MESHES, "MainBody")
    faces = faces[points[faces][:, :, 0].min(1) < 1]
    seen = art.nearest(art.straight(points), points[:, 1], faces, corner, size)
    body = art.trace((seen >= 0).astype(np.uint8), corner, art.FINE)
    # The shell has no corner on its outline, so it takes a wide smoothing.
    body = art.whole(art.smooth(art.whole(body), WIDE))

    # The openings show the inside, and what stands around them is the flat
    # front, so they count as front.
    normal = np.vstack([art.normals(points, faces), (0, -1, 0)])
    seen[art.stencil(openings, corner, size)] = len(faces)
    n = art.facing(seen, normal, seen >= 0, 1.2)

    def part(where):
        shape = art.solid(art.trace(((seen >= 0) & where).astype(np.uint8), corner, art.FINE))
        return art.whole(art.smooth(art.whole(shape), WIDE))

    # Light falls on the edge from above, so it is as wide at the top, where
    # the shell turns quickly, as at the side. It runs out to a point where
    # the grip turns under. What the edge and the foot leave of the front is
    # what gets smoothed, so both reach the outline everywhere.
    edge = n[..., 1] + 0.62 + 0.45 * np.maximum(0, n[..., 2]) + np.minimum(0, n[..., 2] + 0.05) > 0
    foot = n[..., 1] + 0.12 - 1.2 * n[..., 2] > 0
    return body, body.difference(part(~edge)), body.difference(part(~foot))


def seam():
    """The line between the left grip and the front, drawn on past the
    outline at both ends. The mesh has it as a strip half a millimeter wide,
    so it runs in the middle between the strip's two long sides."""
    points, faces = art.mesh(MESHES, "Seams")
    strip = art.union(art.straight(points), faces[points[faces][:, :, 0].max(1) < 0])
    ring = np.array(art.solid(strip).exterior.coords)[:-1]
    clear = (ring[:, 0] > -148) & (ring[:, 1] > -57.4)
    first = int(np.argmax(clear & ~np.roll(clear, 1)))
    ring, clear = np.roll(ring, -first, 0), np.roll(clear, -first)
    one, _, two, _ = np.split(ring, np.nonzero(np.diff(clear))[0] + 1)
    line = (along(one) + along(two[::-1])) / 2
    line = art.soften(line, 0.6 * len(line) / LineString(line).length)
    ends = line[0] + 1.5 * (line[0] - line[25]), line[-1] + 1.5 * (line[-1] - line[-26])
    return np.concatenate([ends[:1], line, ends[1:]])


def along(run, count=1000):
    """An open line by a fixed number of points, all equally far apart."""
    return art.even(run, LineString(run).length / (count - 1))


def speaker():
    """The slots of the left speaker. The mesh has every opening of the shell
    in one part: these lie in the front, below the screen's middle."""
    points, faces = art.mesh(MESHES, "Openings")
    at = points[faces]
    left = (at[:, :, 1].max(1) < 0.05) & (at[:, :, 2].max(1) < -30) & (at[:, :, 0].max(1) < 0)
    return art.union(art.straight(points), faces[left])


def bumper_top():
    """The part of the left bumper that faces up rather than to the front."""
    points, faces = art.mesh(MESHES, "L1")
    flat = BUMPER(points)
    corner = flat.min(0) - 1
    size = tuple(np.ceil((flat.max(0) + 1 - corner) * art.FINE).astype(int))
    seen = art.nearest(flat, points[:, 1] - 0.6 * points[:, 2], faces, corner, size)
    n = art.facing(seen, art.normals(points, faces), seen >= 0, 0.35)
    top = art.trace(((seen >= 0) & (n[..., 2] > 0.55)).astype(np.uint8), corner, art.FINE)
    return art.smooth(art.solid(top), 0.8, corner=70)


def from_behind(p):
    """Seen from behind by an eye that stands below the rear buttons and
    toward the middle, and turned over so the left ones stay on the left. What
    stands out from the back is nearer to the eye, so it is larger."""
    x, z, far = REAR_EYE
    near = far / (far - (p[:, 1] - BACK))
    return np.stack([x + (p[:, 0] - x) * near, z + (p[:, 2] - z) * near], 1)


def moved_from_behind(x, z):
    """The same view moved, with the depth as that eye sees it."""
    return lambda p: np.column_stack([from_behind(p) + [x, z], -p[:, 1]])


def rear_buttons(body):
    """L4 and L5 beside the left grip, each with the half that bends around
    the grip and the projection that puts it there. On the Deck the two are
    alike. The upper one stands farther above the eye, so it is slanted
    more."""
    out, moves = {}, {}
    for name in ("L4", "L5"):
        points, faces = art.mesh(MESHES, name)
        normal = art.normals(points, faces)
        # The walls go on into the shell, where nobody sees them.
        shape = art.union(from_behind(points), faces[normal[:, 1] > 0.05])
        shape = art.solid(art.smooth(shape, 0.9))
        # The crease between the halves: where the surface stops facing
        # straight to the back, in the middle of the button's height.
        low, high = points.min(0), points.max(0)
        middle = (low[2] + high[2]) / 2
        corner, size = np.array([low[0], middle - 1]), (int((high[0] - low[0]) * art.FINE), 2 * art.FINE)
        seen = art.nearest(art.straight(points), -points[:, 1], faces, corner, size)
        row = art.facing(seen, normal, seen >= 0, 0.35)[art.FINE, :, 1]
        k = np.nonzero(row[:int(0.7 * len(row))] < 0.9)[0].max()
        depth = points[faces[seen[art.FINE, k]], 1].mean()
        crease = from_behind(np.array([(low[0] + k / art.FINE, depth, z) for z in (middle - 30, middle + 30)]))
        side = Polygon([*crease, (-200, crease[1][1]), (-200, crease[0][1])])
        # At its own height, and out to the left until the gap to the body is
        # right.
        moves[name] = body.bounds[0] - REAR_GAP - shape.bounds[2], middle - shape.envelope.centroid.y
        out[name] = [affinity.translate(s, *moves[name]) for s in (shape, side)]
    # On the Deck the gap between the two is 2 mm. They are moved apart until
    # it is as wide as the one to the body.
    apart = (REAR_GAP - out["L4"][0].distance(out["L5"][0])) / 2
    return {name: [*(affinity.translate(s, 0, way * apart) for s in out[name]), moved_from_behind(moves[name][0], moves[name][1] + way * apart)]
            for name, way in (("L4", 1), ("L5", -1))}


def cap(sheet, x, y):
    """A stick from above: the knurled rubber ring and the dished cap."""
    sheet.part(art.disc(x, y, CAP_R), RUBBER, LINE)
    ticks = [LineString([(x + c * 6.75, y + s * 6.75), (x + c * 7.45, y + s * 7.45)]).buffer(0.11, cap_style=2)
             for c, s in ((np.cos(a), np.sin(a)) for a in np.arange(60) * np.pi / 30)]
    sheet.paint(unary_union(ticks), KNURL)
    sheet.part(art.disc(x, y, DISH_R), DISH, THIN, ink=art.drawn("sticks", art.INK, -0.5))


def places(sheet, front, body, bumper, trigger, rear):
    """Which place of the front each pixel shows. The left half is mirrored,
    but a front picture runs on, so the right side has views of its own."""
    parts = []
    for names, side, seen in ((("Shoulder-Left-Trigger", "L1", "L4", "L5"), lambda shape: shape, lambda project: project),
                              (("Shoulder-Right-Trigger", "R1", "R4", "R5"), art.flip, art.flipped)):
        views = (trigger, TRIGGER), (bumper, BUMPER), *((shape, project) for shape, _, project in rear.values())
        parts += [(front, name, seen(project), "front", side(shape).buffer(LINE / 2)) for name, (shape, project) in zip(names, views)]
    return art.where_on(sheet, [*parts, (front, None, art.straight, "front", body.buffer(LINE / 2))])


def build(out_dir):
    """Draw the base and every press picture, and return where each of them
    stands on the base."""
    control = {name: art.outline(MESHES, name) for name in ("Back", "Special", "B1", "B2", "B3", "B4", "Screen")}
    arms = [art.outline(MESHES, n) for n in ("DPadUp", "DPadDown", "DPadLeft", "DPadRight")]
    cross = art.solid(unary_union(arms).buffer(0.3).buffer(-0.3))
    pad, slots = art.outline(MESHES, "LeftPadTouch"), speaker()
    body, edge, foot = shell(unary_union([
        art.disc(*STICK, 15), *[s.buffer(0.8) for s in (pad, cross, control["Back"], control["Special"], slots)]]))
    line = seam()
    grip = Polygon([*line, (-200, 100), (-200, -100)]).buffer(0)
    bumper = art.outline(MESHES, "L1", BUMPER, 0.5)
    trigger = art.outline(MESHES, "Shoulder-Left-Trigger", TRIGGER, 0.5)
    rear = rear_buttons(body)

    left, low, _, _ = unary_union([body, *[shape for shape, _, _ in rear.values()]]).buffer(LINE / 2).bounds
    high = trigger.buffer(LINE / 2).bounds[3]
    half, above = (int(np.ceil(v * SCALE)) + MARGIN for v in (-left, high))
    height = above + int(np.ceil(-low * SCALE)) + MARGIN
    sheet = art.Sheet(2 * half, height, (half, above), SCALE, COLORS)

    # Only the trigger's top shows over the bumper. It is lit along its crest.
    inside = sheet.part(trigger, TRIGGER_CREST, LINE)
    sheet.paint(affinity.translate(trigger, 0.8, -2.6).intersection(inside), TRIGGER_TOP)
    inside = sheet.part(bumper, BUMPER_FRONT, LINE)
    sheet.paint(bumper_top().intersection(inside), BUMPER_TOP)
    inside = sheet.part(body, BODY, LINE)
    sheet.paint(edge.intersection(inside), EDGE)
    sheet.paint(foot.intersection(inside), FOOT)
    grip = grip.intersection(inside)
    sheet.paint(grip, GRIP)
    sheet.paint(edge.intersection(grip), GRIP_EDGE)
    sheet.paint(foot.intersection(grip), GRIP_FOOT)
    sheet.paint(LineString(line).buffer(THIN / 2).intersection(inside), art.INK)
    sheet.paint(art.disc(*STICK, COLLAR_R), SLOPE_LINE)
    sheet.paint(art.disc(*STICK, COLLAR_R - 0.2), SLOPE)
    sheet.paint(art.disc(*STICK, CREST_R), CREST)
    sheet.part(art.disc(*STICK, WELL_R), art.WELL, LINE)
    sheet.paint(art.disc(*STICK, DOME_R), DOME)
    inside = sheet.part(pad, PAD_RIM, LINE)
    sheet.paint(inside.buffer(-0.5), PAD)
    for name, paint in (("Back", SMALL), ("Special", GUIDE)):
        sheet.part(control[name], paint, LINE)
    sheet.paint(slots, art.WELL)
    for shape, side, _ in rear.values():
        inside = sheet.part(shape, REAR, LINE)
        sheet.paint(side.intersection(inside), REAR_SIDE)
    sheet.mirror()
    # The button with the three dots is the mirror image of STEAM, and a small
    # button like View and Menu.
    sheet.hand_over(art.flip(control["Special"]).buffer(LINE), "guide", "small")

    sheet.part(control["Screen"], GLASS, LINE)
    w, h = DISPLAY
    sheet.paint(box(-w / 2, -h / 2, w / 2, h / 2), SCREEN)
    for x, z in MICROPHONES:
        sheet.paint(art.disc(x, z, 0.5), art.WELL)
    above_body = body.buffer(LINE / 2)
    for name in ("VolumeUp", "VolumeDown"):
        button = art.outline(MESHES, name)
        sheet.paint(button.buffer(LINE / 2).difference(above_body), VOLUME.outline())
        sheet.paint(button.buffer(-LINE / 2).difference(above_body), VOLUME)
    sheet.part(cross, CROSS, LINE)
    for name in ("B1", "B2", "B3", "B4"):
        sheet.part(control[name], BUTTON, LINE)
    for name in ("B1-Symbol", "B2-Symbol", "B3-Symbol", "B4-Symbol", "ThreeDots"):
        sheet.paint(art.sign(MESHES, name), art.drawn(SIGNS.get(name, "signs"), art.SIGN))
    for name in ("BackIcon", "StartIcon", "SteamText"):
        sheet.paint(art.sign(MESHES, name).buffer(BOLDER), art.drawn("signs", art.SIGN))
    for name, at in (("L4", rear["L4"][0]), ("L5", rear["L5"][0]),
                     ("R4", art.flip(rear["L4"][0])), ("R5", art.flip(rear["L5"][0]))):
        middle = at.envelope.centroid
        sheet.paint(art.place(art.sign(MESHES, name + "-Symbol", art.face_on),
                              middle.x, middle.y, REAR_NAME), NAME)
    art.write(os.path.join(out_dir, "SD_base.png"), sheet.image())

    # The sticks at rest stand over their wells. They move, so they are
    # pictures of their own.
    stick = art.Sheet(sheet.width, sheet.height, sheet.origin, SCALE, COLORS)
    cap(stick, *STICK)
    stick.mirror()
    caps = {"LeftThumbRing": stick.cut(0, half), "RightThumbRing": stick.cut(half)}

    front, everywhere = art.front_of(MESHES), box(-half, -height, half, height)
    pictures = {"SD_base": (sheet, places(sheet, front, body, bumper, trigger, rear), None)}
    for name, (one, _, _) in caps.items():
        pictures["SD_" + name] = one, art.where_on(one, [(front, None, art.straight, "front", everywhere)]), None
    art.keep(out_dir, pictures, COLORS)

    results = []

    def put(name, kind, picture, x, y):
        file = f"SD_{name}.png"
        art.write(os.path.join(out_dir, file), picture)
        h, w = picture.shape[:2]
        results.append((file, name, kind, x, y, w, h))

    def pair(left_name, right_name, kind, picture, x, y):
        """A picture on the left and its mirror image on the right."""
        put(left_name, kind, picture, x, y)
        put(right_name, kind, picture[:, ::-1], sheet.width - x - picture.shape[1], y)

    def press(shape):
        """The press picture of a part with its outline."""
        return sheet.press(art.solid(shape))

    def lined(shape):
        return shape.buffer(LINE / 2)

    # Each press picture covers its part with the outline, as far as it shows.
    # A pull fills the trigger's from the bottom. Its thin ends, where the
    # ring would leave no room for the wash, are cut off. Otherwise the first
    # third of a pull would fill nothing else.
    ring = art.RING_PX / SCALE
    shows = lined(trigger).difference(lined(bumper)).difference(lined(body))
    pair("LeftTrigger", "RightTrigger", "Trigger", *press(shows.buffer(-ring).buffer(ring)))
    pair("LeftShoulder", "RightShoulder", "Button", *press(lined(bumper).difference(lined(body))))
    for name, mesh in (("ButtonA", "B1"), ("ButtonB", "B2"), ("ButtonX", "B3"), ("ButtonY", "B4")):
        put(name, "Button", *press(lined(control[mesh])))

    # The d-pad is one piece. Each direction is the arm up to the two
    # diagonals through the middle.
    middle = cross.envelope.centroid
    for name, (dx, dz) in (("DPadUp", (0, 1)), ("DPadDown", (0, -1)), ("DPadLeft", (-1, 0)), ("DPadRight", (1, 0))):
        reach = [(dx * 40 + dz * 40, dz * 40 + dx * 40), (dx * 40 - dz * 40, dz * 40 - dx * 40)]
        sector = affinity.translate(Polygon([(0, 0), *reach]), middle.x, middle.y)
        put(name, "Button", *press(lined(cross).intersection(sector)))
    pair("ButtonBack", "ButtonStart", "Button", *press(lined(control["Back"])))
    pair("ButtonGuide", "ButtonQuickAccess", "Button", *press(lined(control["Special"])))

    for name, (one, x, y) in caps.items():
        put(name, "StickRing", one.image(), x, y)
    pair("LeftThumbButton", "RightThumbButton", "StickClick", *press(art.disc(*STICK, DISH_R + THIN / 2)))

    # Where a finger is on a trackpad: the same field as its click.
    pair("LeftTouchpadClick", "RightTouchpadClick", "Button", *press(lined(pad)))
    for name in ("LeftTouchpad", "RightTouchpad"):
        click = next(i for i, r in enumerate(results) if r[1] == name + "Click")
        results.insert(click + 1, ("", name, "Touchpad", *results[click][3:]))

    # PadForge's paddles 1 to 4 are R4, L4, R5 and L5.
    pair("Paddle2", "Paddle1", "Button", *press(lined(rear["L4"][0])))
    pair("Paddle4", "Paddle3", "Button", *press(lined(rear["L5"][0])))

    return {"base_width": sheet.width, "base_height": sheet.height, "results": results}
