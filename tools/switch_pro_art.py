"""Draw the first Switch Pro Controller's 2D art from its own shapes.

Every outline of the picture is taken from the 3D model (3DModels/SwitchPro)
and painted in flat tones with the means of flat_art.py, in the manner of the
Switch 2 Pro Controller's picture (switch_2_pro_art.py). Nothing is traced
from a photo. What the surfaces are made of is asked of the model's atlas, so
each colorway of the model shows on this picture too.

Views. The body and everything on its front are drawn straight on. From there
the bumpers and the black piece between them show a sliver, and ZL, ZR and the
four player lamps nothing. What lies behind the upper edge is raised over it,
and the more the further back it lies. ZL and ZR go by a measure of their own,
so that they stand clear of the bumpers. The window of the player lamps lies in
the lower edge and looks down, so it is lowered in the same way.

Tones. The rolled upper edge of the front plate, the light that falls on the
shell below it and the dark side of the grips are read off the direction the
surface faces. The plate is clear, and its rolled edge is darker than the rest
because the dark inside shows there. The dots on the grips stand where the
model has them, and so do the ribs and posts behind the plate. Those have a
plain color of their own, which a colorway that colors the plate covers,
because nothing shows through a color.

Signs. The letters, the arrows, the logo and the word below it are meshes of
their own. Minus, plus, the house and the letters on the bumpers and triggers
are pressed into their keys, in the shapes and at the places that
switch_pro_model.py gives them. The letters on the bumpers and triggers lie
almost flat to the eye, so they stand upright here.

tools/overlay_positions.py imports this and writes SwitchProLayout from what
build() returns. Rerunning rewrites every NSwitchPro_* file.
"""
import os
import sys

import cv2
import numpy as np
import shapely
from PIL import Image
from scipy.ndimage import gaussian_filter1d
from shapely import affinity
from shapely.geometry import LineString, Polygon, box
from shapely.ops import unary_union

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import flat_art as art  # noqa: E402
import switch_pro_model as model  # noqa: E402
import switch_pro_through as through  # noqa: E402
from switch_2_pro_art import toned  # noqa: E402

MESHES = os.path.join(art.MODELS, "SwitchPro")

SCALE = 9.6                     # canvas pixels per millimeter, as on the Switch 2 Pro's picture
MARGIN = 6                      # empty pixels around the picture

# What lies behind the upper edge of the front moves up by the first number
# for each millimeter it lies further back than the second, and what lies in
# the lower edge moves down.
RAISED, TRIGGER, LOWERED = (0.33, -14.65), (0.48, -14.65), (-0.53, -13.25)

LEFT_STICK, RIGHT_STICK = model.STICKS["Left"], model.STICKS["Right"]
FOOT_R, COLLAR_R, HOLE_R = model.WELL, model.COLLAR, 9.5     # the slope around a stick's ring, the ring, the well in it
CAP_R, DISH_R, NECK_R = 8.55, 6.25, 4.85        # a stick's cap, the dish in it, the stem below it

# The plain colors of the parts, as they are on the real controller.
COLORS = {"shell": (64, 65, 67), "back": (62, 63, 65), "middle": (42, 43, 45), "buttons": (50, 51, 53),
          "dpad": (50, 51, 53), "sticks": (49, 50, 52), "bumpers": (52, 53, 55), "triggers": (52, 53, 55),
          "small": (50, 51, 53), "guide": (50, 51, 53), "grips": (57, 58, 60), "rings": (31, 32, 34),
          "letterA": (198, 200, 201), "letterB": (198, 200, 201), "letterX": (198, 200, 201),
          "letterY": (198, 200, 201), "arrows": (180, 183, 185), "mark": (26, 26, 27)}
# The letters' regions go by place, and the arrows are one.
LETTERS = {"B1": "letterB", "B2": "letterA", "B3": "letterY", "B4": "letterX"}

SEAM_STEP = -0.45               # a seam, or a sign pressed into a part
TOP_STEP, SIDE_STEP = 0.077, -0.19              # where the surface turns to the light, and away from it
RIM_STEP = -0.11                # the plate's rolled upper edge, where the dark inside shows
SHOWN, LIT = (54, 55, 57), (68, 69, 71)         # the clear plate over a rib inside it, and where light falls through
LOGO = (38, 38, 40)             # the black logo as it is drawn, darker than black comes out, so that it stands out from the charcoal
METAL = (150, 149, 145)         # the frame of the port
WINDOW, HOME_RING = (46, 47, 51), (102, 105, 138)   # the window of the lamps, and the ring of light around Home when it is off
DOT_R = 0.2                     # a dot on a grip
L_SIGN, ZL_SIGN = 1.35, 2.0     # height of the letters on a bumper and on a trigger


# ----------------------------------------------------------------------
#  Parts of the model
# ----------------------------------------------------------------------

def fields(name):
    """A part's points and triangles, and the region each triangle shows."""
    points, faces, uv = art.corners(MESHES, name)
    regions = cv2.imread(os.path.join(MESHES, "Shell", "Regions.png"), cv2.IMREAD_UNCHANGED)
    at = np.clip((uv.mean(1) * regions.shape[::-1]).astype(int), 0, np.array(regions.shape[::-1]) - 1)
    return points, faces, regions[at[:, 1], at[:, 0]]


def top_sign(text, x, y, height):
    """The letters on a bumper or a trigger as one reads them from above, and
    the place of their middle in space. `height` gives how high the top of
    the key stands at a place."""
    sign = model.word(text, x, y)
    at = np.array([sign.envelope.centroid.coords[0]])
    return sign, np.c_[at, height(at)]


class Strokes(through.Sheet):
    """What shows through the front plate, with sharp edges: the ribs, posts
    and frames, and the holes where light falls through. The marks that the
    pins left are fainter than all of it and stay away."""

    def __init__(self):
        self.size = (through.RIGHT - through.LEFT) * through.FINE, (through.HIGH - through.LOW) * through.FINE
        self.dark, self.holes = np.zeros(self.size[::-1], np.uint8), np.zeros(self.size[::-1], np.uint8)

    def layer(self, shade, draw, soft=None):
        image = Image.new("L", self.size, 0)
        draw(through.Pen(image))
        if shade < 1 or shade >= 1.05:
            into = self.dark if shade < 1 else self.holes
            np.maximum(into, np.asarray(image), out=into)

    def shapes(self):
        return [art.smooth(art.trace(np.ascontiguousarray(a[::-1]), np.array([through.LEFT, through.LOW], float), through.FINE), 0.06, corner=30, reach=0.3)
                for a in (self.dark, self.holes)]


def on_top(shape):
    """A flat shape on the black piece over the front, in the raised view."""
    shape = shapely.segmentize(shape, 0.2)
    return shapely.transform(shape, lambda p: art.lifted(*RAISED)(np.c_[p, model.top_height(p[:, 0], p[:, 1])]))


# ----------------------------------------------------------------------
#  The body and what stands over its edges
# ----------------------------------------------------------------------

def shell(openings):
    """The body, its left grip, the plate's rolled upper edge, what turns to
    the light and the sides that face in and down."""
    corner, size = np.array([-77.0, -54.0]), (int(78 * art.FINE), int(105 * art.FINE))
    points, faces, region = fields("MainBody")
    near = points[faces][:, :, 0].min(1) < 1
    faces, region = faces[near], region[near]
    normal = art.normals(points, faces)
    seen = art.nearest(art.straight(points), points[:, 1], faces, corner, size)

    def area(where):
        return art.solid(art.trace(where.astype(np.uint8), corner, art.FINE))

    # The lower edge is one even line from grip to grip. The window of the
    # lamps is a part of its own.
    body = area(seen >= 0)
    low = body.intersection(LineString([(-15, -60), (-15, 0)])).bounds[1]
    body = body.difference(box(-15, -60, 1, low)).union(box(-15, low, 1, low + 1))
    # The ends of the grips are the coarsest part of the mesh and take the
    # most smoothing.
    line = art.even(np.array(art.whole(body).exterior.coords), 0.05)[:-1]
    fine, calm = (gaussian_filter1d(line, s / 0.05, axis=0, mode="wrap") for s in (1.0, 3.0))
    share = np.clip((-26 - line[:, 1:]) / 12, 0, 1)
    body = art.whole(Polygon(fine * (1 - share) + calm * share))
    grip = art.smooth(area((seen >= 0) & (region[seen] == art.REGIONS.index("grips"))).buffer(0.3).buffer(-0.3), 0.8)
    grip = art.solid(unary_union([grip, body.difference(art.solid(grip.buffer(2).union(body.buffer(-2)))).buffer(0)]))

    # Only the outer surface counts: the openings show the inside.
    skin = (seen >= 0) & ~art.stencil(openings.buffer(0.35), corner, size)
    x, y, z = np.moveaxis(art.facing(seen, normal, skin, 1.2), 2, 0)
    rolled = art.facing(seen, normal, skin, 0.35)[..., 2] > 0.58
    light = (y + 0.58 + 0.45 * np.maximum(0, z) + 1.5 * np.minimum(0, z + 0.05) > 0) | (z > 0.42)
    dark = 0.8 * x - 0.6 * z > 0.42
    return body, grip, *(toned(body, art.whole(area(where & skin)), body.buffer(-inside), calm)
                         for where, inside, calm in ((rolled, 0.3, 1.0), (light, 0.8, 2.0), (dark, 0.8, 3.0)))


def top_plate():
    """The black piece between the bumpers, up to its highest line, which is
    a shallow arc."""
    points, faces = art.mesh(MESHES, "TopPiece")
    flat = art.lifted(*RAISED)(points)
    shape = art.union(flat, faces[np.abs(flat[faces][:, :, 0]).max(1) < 30])
    x = np.linspace(-24, 24, 49)
    high = np.array([shape.intersection(LineString([(a, 40), (a, 70)])).bounds[3] for a in x])
    arc = np.polynomial.Polynomial.fit(x ** 2, high, 2)
    x = np.linspace(-32, 32, 129)
    return Polygon([(-32, 44), *np.stack([x, arc(x ** 2)], 1), (32, 44)])


def shoulder(name, rise, front):
    """A bumper or a trigger in the raised view. It is carried down to where
    it stands from straight in front, so its ends go in behind the body."""
    points, faces = art.mesh(MESHES, name)
    steps = [art.union(art.lifted(k, front)(points), faces) for k in np.linspace(0, rise, 10)]
    shape = art.smooth(unary_union(steps).buffer(0.2).buffer(-0.2), 0.6)
    return art.solid(shape.buffer(-0.9).buffer(0.9))


def bumper_top(bumper):
    """The part of the left bumper behind its front slope."""
    points, faces = art.mesh(MESHES, "L1")
    flat = art.lifted(*RAISED)(points)
    corner = flat.min(0) - 1
    size = tuple(np.ceil((flat.max(0) + 1 - corner) * art.FINE).astype(int))
    seen = art.nearest(flat, points[:, 1], faces, corner, size)
    n = art.facing(seen, art.normals(points, faces), seen >= 0, 0.4)
    top = art.solid(art.trace(((seen >= 0) & (n[..., 1] > -0.45)).astype(np.uint8), corner, art.FINE))
    return toned(bumper, top, bumper.buffer(-0.5), 1.2)


def lamp_window(body):
    """The black window in the lower edge, lowered, and its four lamps in the
    middle of what shows of it."""
    points, faces = art.mesh(MESHES, "LampWindow")
    window = art.solid(art.smooth(art.union(art.lifted(*LOWERED)(points), faces), 0.3))
    x0, y0, x1, y1 = window.difference(body).bounds
    return window, [art.place(box(0, 0, 1.15, 0.8).buffer(0.2), art.mesh(MESHES, f"LED{n}")[0][:, 0].mean(), (y0 + y1) / 2) for n in (1, 2, 3, 4)]


# ----------------------------------------------------------------------
#  The picture
# ----------------------------------------------------------------------

def key(sheet, shape, tone, gap):
    """A key in its hole, which is dark all around it."""
    sheet.paint(gap, art.WELL)
    sheet.paint(shape, tone)


def ring(x, y, outer, inner):
    return art.disc(x, y, outer).difference(art.disc(x, y, inner))


def cap(sheet, x, y):
    """A stick from above: the grooved rim and the smooth dish in it."""
    sheet.part(art.disc(x, y, CAP_R), art.Tone("sticks", -0.13))
    for r in (7.05, 7.5, 7.95):
        sheet.paint(ring(x, y, r + 0.08, r - 0.08), art.Tone("sticks", 0.06))
    sheet.part(art.disc(x, y, DISH_R), art.Tone("sticks", 0.04), art.THIN)


def grip_dots(grip):
    """The dots on the left grip."""
    _, places, holds = model.grid_places(model.DOTS_FRONT)
    room = grip.buffer(-0.75)
    found = [art.disc(-x, z, DOT_R) for x, z in places[holds]]
    return [d for d in found if room.contains(d)]


def build(out_dir):
    """Draw the base and every press picture, and return where each of them
    stands on the base."""
    control = {n: art.outline(MESHES, n) for n in ("B1", "B2", "B3", "B4", "Back", "Start", "Special", "Capture")}
    cross = art.smooth(unary_union([art.outline(MESHES, n) for n in ("DPadUp", "DPadDown", "DPadLeft", "DPadRight")]).buffer(0.05).buffer(-0.05), 0.15)
    hole = affinity.translate(model.cross(23.7, 24.0, 8.55, 8.55, 1.1, 0.12), *model.PAD)
    gaps = {n: art.disc(*control[n].envelope.centroid.coords[0], r) for n, r in
            (("B1", model.KEYHOLE), ("B2", model.KEYHOLE), ("B3", model.KEYHOLE), ("B4", model.KEYHOLE), ("Back", 3.45), ("Start", 3.45), ("Special", 4.55))}
    gaps["Capture"] = model.CAPTURE_HOLE
    body, grip, rim, light, dark = shell(unary_union([
        art.disc(*LEFT_STICK, FOOT_R + 0.5), art.disc(*RIGHT_STICK, FOOT_R + 0.5), hole, *(g.buffer(0.9) for g in gaps.values())]))
    plate, bumper = top_plate(), shoulder("L1", *RAISED)
    trigger = shoulder("Shoulder-Left-Trigger", *TRIGGER)
    window, lamps = lamp_window(body)
    raised, turned = art.lifted(*RAISED), art.lifted(*TRIGGER)

    left, low, _, _ = body.buffer(art.LINE / 2).bounds
    high = trigger.buffer(art.LINE / 2).bounds[3]
    half, above = (int(np.ceil(v * SCALE)) + MARGIN for v in (-left, high))
    height = above + int(np.ceil(-low * SCALE)) + MARGIN

    def sheet_of():
        return art.Sheet(2 * half, height, (half, above), SCALE, COLORS)

    sheet = sheet_of()
    sheet.part(plate, art.Tone("middle"))
    inside = sheet.part(bumper, art.Tone("bumpers", -0.06))
    sheet.paint(bumper_top(bumper).intersection(inside), art.Tone("bumpers", 0.07))
    sheet.mirror()
    sheet.part(window, WINDOW)
    for lamp in lamps:
        sheet.paint(lamp, art.LAMP)
    # The grips take over the shell's tones and its outline.
    inside = sheet.part(body, art.Tone("shell"))
    zones = [(rim, RIM_STEP), (light.difference(rim), TOP_STEP), (dark, SIDE_STEP)]
    for where, step in zones:
        sheet.paint(where.intersection(inside), art.Tone("shell", step))
    zones.append((body.difference(unary_union([rim, light, dark])), 0))
    grips = art.both(grip)
    sheet.hand_over(grips.union(grips.buffer(0.6).difference(body)), "shell", "grips")
    # Each dot is a bright point with a little shade below it, so that it
    # shows on a white grip too.
    for dot in grip_dots(grip):
        step = next(step for where, step in zones if where.intersects(dot.centroid))
        for one in (dot, art.flip(dot)):
            sheet.paint(affinity.translate(one, 0, -0.1), art.Tone("grips", step - 0.08))
            sheet.paint(one, art.Tone("grips", step + 0.08))
    sheet.paint(grips.boundary.buffer(art.THIN / 2).intersection(body.buffer(-0.5)), art.Tone("shell", SEAM_STEP))

    # The port in its metal frame, the sync button and the charging lamp.
    sheet.paint(on_top(model.signs.slab(-4.9, -6.9, 4.6, -2.8, 2.0, 2.0)), art.WELL)
    sheet.paint(on_top(model.signs.slab(-4.62, -6.5, 4.32, -3.2, 1.63, 1.63)), METAL)
    sheet.paint(on_top(model.signs.slab(-4.3, -5.9, 4.0, -3.8, 1.0, 1.0)), art.WELL)
    sync = on_top(art.disc(-10.1, -4.95, 1.5))
    sheet.paint(on_top(art.disc(-10.1, -4.95, 2.2)), art.WELL)
    sheet.paint(sync, art.Tone("small"))
    x, z = on_top(art.disc(9.85, -4.95, 0.47)).centroid.coords[0]
    sheet.paint(art.disc(x, z, 0.3), art.LAMP)
    for text, x in (("L", -42.42), ("R", 40.1)):
        letter, at = top_sign(text, x, -9.75, model.l_top)
        sheet.paint(art.place(letter, *raised(at)[0], L_SIGN), art.Tone("bumpers", SEAM_STEP))

    shown, lit = through.front_strokes(Strokes).shapes()
    face = body.buffer(-art.LINE).difference(grips.buffer(0.3))
    for strokes, plain in ((shown, SHOWN), (lit, LIT)):
        for where, step in zones:
            sheet.paint(strokes.intersection(where).intersection(face), art.Tone("shell", step, plain))

    for at in (LEFT_STICK, RIGHT_STICK):
        sheet.paint(art.disc(*at, FOOT_R + 0.1), art.Tone("shell", SEAM_STEP))
        sheet.paint(art.disc(*at, FOOT_R - 0.1), art.Tone("shell", TOP_STEP))
        sheet.part(art.disc(*at, COLLAR_R), art.Tone("rings"), art.THIN)
        sheet.paint(art.disc(*at, HOLE_R), art.WELL)
        sheet.paint(art.disc(*at, CAP_R), art.Tone("sticks", -0.62))
        sheet.part(art.disc(*at, NECK_R), art.Tone("sticks", -0.45), art.THIN)
    key(sheet, cross, art.Tone("dpad"), hole)
    for n in ("B1", "B2", "B3", "B4"):
        key(sheet, control[n], art.Tone("buttons"), gaps[n])
    for n in ("Back", "Start", "Capture"):
        key(sheet, control[n], art.Tone("small"), gaps[n])
    sheet.paint(art.disc(model.CAPTURE[0] + 0.1, model.CAPTURE[1] + 0.05, 2.05), art.Tone("small", SEAM_STEP))
    sheet.paint(art.disc(model.CAPTURE[0] + 0.1, model.CAPTURE[1] + 0.05, 2.05 - 0.28), art.Tone("small", -0.06))
    key(sheet, ring(*model.HOME, 4.36, 3.4), HOME_RING, gaps["Special"])
    sheet.paint(control["Special"], art.Tone("guide"))

    for n, region in LETTERS.items():
        sheet.paint(art.sign(MESHES, n + "-Symbol"), art.Tone(region))
    for n in ("DPadUp", "DPadDown", "DPadLeft", "DPadRight"):
        sheet.paint(art.sign(MESHES, n + "-Symbol"), art.Tone("arrows"))
    bar = box(-1.75, -0.36, 1.75, 0.36)
    for sign, region, at in ((bar, "small", model.MINUS), (bar.union(affinity.rotate(bar, 90)), "small", model.PLUS), (model.HOUSE, "guide", model.HOME)):
        sheet.paint(affinity.translate(sign, *at), art.Tone(region).outline())
    sheet.paint(art.sign(MESHES, "Logo"), art.drawn("mark", LOGO))
    art.write(os.path.join(out_dir, "NSwitchPro_base.png"), sheet.image())

    # The foot of a stick is wider than the hole in the ring over it.
    pictures = {"NSwitchPro_base": (sheet, art.where_on(sheet, [
        (MESHES, "TopPiece", raised, "body", plate), (MESHES, "SyncButton", raised, "body", sync),
        (MESHES, "L1", raised, "body", bumper), (MESHES, "R1", raised, "body", art.flip(bumper)),
        (MESHES, "MainBody", art.straight, "body", body), (MESHES, "StickRings", art.straight, "body", None),
        *((MESHES, n, art.straight, "body", art.disc(*at, HOLE_R)) for n, at in (("LeftStickClick", LEFT_STICK), ("RightStickClick", RIGHT_STICK))),
        *((MESHES, n, art.straight, "body", None) for n in ("DPadUp", "DPadDown", "DPadLeft", "DPadRight", *control))]), None)}

    results = []

    def put(name, kind, picture, x, y):
        file = f"NSwitchPro_{name}.png"
        art.write(os.path.join(out_dir, file), picture)
        h, w = picture.shape[:2]
        results.append((file, name, kind, x, y, w, h))

    def moving(name, kind, drawn, left, right, mesh, project):
        """A part that moves, cut from the sheet it is drawn on, with maps of
        its own."""
        one, x, y = drawn.cut(left, right)
        pictures["NSwitchPro_" + name] = one, art.where_on(one, [(MESHES, mesh, project, "body", None)]), None
        put(name, kind, one.image(), x, y)

    def pair(left_name, right_name, kind, picture, x, y):
        """A picture on the left and its mirror image on the right."""
        put(left_name, kind, picture, x, y)
        put(right_name, kind, picture[:, ::-1], sheet.width - x - picture.shape[1], y)

    # Each press picture covers its part with the outline, as far as it shows.
    line = art.LINE / 2
    bumper_seen = bumper.buffer(line).difference(body.buffer(line))
    trigger_seen = trigger.buffer(line).difference(bumper.buffer(line)).difference(body.buffer(line))
    pair("LeftTrigger", "RightTrigger", "Trigger", *sheet.press(art.solid(trigger_seen)))

    # The triggers at rest stand behind everything, in pictures of their own.
    # Most of each is out of sight.
    rest = sheet_of()
    rest.part(trigger, art.Tone("triggers", -0.1))
    rest.mirror()
    for text, x in (("ZL", -43.71), ("ZR", 39.5)):
        letters, at = top_sign(text, x, 2.17, model.zl_top)
        rest.paint(art.place(letters, *turned(at)[0], ZL_SIGN), art.Tone("triggers", SEAM_STEP))
    moving("LeftTriggerBase", "TriggerBase", rest, 0, half, "Shoulder-Left-Trigger", turned)
    moving("RightTriggerBase", "TriggerBase", rest, half, None, "Shoulder-Right-Trigger", turned)

    for name, mesh in (("ButtonA", "B1"), ("ButtonB", "B2"), ("ButtonX", "B3"), ("ButtonY", "B4")):
        put(name, "Button", *sheet.press(gaps[mesh]))
    # The d-pad is one piece. Each direction is the arm up to the two
    # diagonals through the middle.
    for name, dx, dz in (("DPadUp", 0, 1), ("DPadDown", 0, -1), ("DPadLeft", -1, 0), ("DPadRight", 1, 0)):
        sector = Polygon([(0, 0), (40 * (dx + dz), 40 * (dx + dz)), (40 * (dx - dz), 40 * (dz - dx))])
        put(name, "Button", *sheet.press(hole.intersection(affinity.translate(sector, *model.PAD))))
    pair("LeftShoulder", "RightShoulder", "Button", *sheet.press(art.solid(bumper_seen)))
    for name, mesh in (("ButtonBack", "Back"), ("ButtonStart", "Start"), ("ButtonGuide", "Special"), ("ButtonShare", "Capture")):
        put(name, "Button", *sheet.press(gaps[mesh]))

    # The sticks at rest stand over their wells. They move, so they are
    # pictures of their own.
    sticks = sheet_of()
    for at in (LEFT_STICK, RIGHT_STICK):
        cap(sticks, *at)
    moving("LeftThumbRing", "StickRing", sticks, 0, half, "Joystick-Left-Ring", art.straight)
    moving("RightThumbRing", "StickRing", sticks, half, None, "Joystick-Right-Ring", art.straight)
    for name, at in (("LeftThumbButton", LEFT_STICK), ("RightThumbButton", RIGHT_STICK)):
        put(name, "StickClick", *sheet.press(art.disc(*at, DISH_R + line)))

    art.keep(out_dir, pictures, COLORS)
    return {"base_width": sheet.width, "base_height": sheet.height, "results": results}
