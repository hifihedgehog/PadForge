"""Draw the Switch 2 Pro Controller's 2D art from its own shapes.

PadForge has a 3D model of this controller, so every outline of the
picture is taken from those meshes (3DModels/Switch2Pro) and painted in
flat tones with the means of flat_art.py. Nothing is traced from a photo.

Views. The body and everything on its front are drawn straight on. From
there the bumpers and the light plate between them show a sliver, and the
triggers and the player lamps nothing, so what lies behind the faceplate is
raised over the upper edge, and the more the further back it lies. The
triggers go by a measure of their own, which leaves them a little lower.

Tones. The shell's light edge, the dark side of the grips and the top of the
bumpers are read off the direction the surface faces. Where one tone meets
the next, the mesh gives the course and the line is drawn as one calm curve.

Colorways. Each surface is painted in a tone of the region that the model's
atlas gives it: the faceplate is the shell, the housing around it is the
grips, and the light plate on the top is the middle. The dome in a stick's
well and the cap over it are one region, the sticks, though one is light
gray and the other black on this controller.

Signs. The letters, the arrows and the logo are meshes of their own. Minus,
plus, the house, the C and the names of the rear buttons are sunk into
their buttons, and only the texture tells them apart.

The rear buttons GL and GR stand beside the grips at their own height, in
the outline they have from behind, turned over so the left one stands on
the left. They are drawn a little larger than they are. Their names are
larger still, upright and as heavy as the names on the other pictures, so
they can be read.

tools/overlay_positions.py imports this and writes Switch2ProLayout from
what build() returns. Rerunning rewrites every NSwitch2Pro_* file.
"""
import os
import sys

import cv2
import numpy as np
from scipy.ndimage import gaussian_filter1d
from scipy.sparse import coo_matrix
from scipy.sparse.csgraph import connected_components
from shapely import affinity
from shapely.geometry import LineString, Polygon, box
from shapely.ops import split, unary_union

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import flat_art as art  # noqa: E402

MESHES = os.path.join(art.MODELS, "Switch2Pro")

SCALE = 9.6                     # canvas pixels per millimeter
MARGIN = 6                      # empty pixels around the picture
LINE = art.LINE / 2             # how far an outline reaches to either side

# What lies behind the faceplate's upper edge moves up by the first number
# for each millimeter it lies further back than the second. The triggers
# stand a little lower, so that their inner ends go in behind the bumpers
# and do not run along their slopes.
RAISED, TRIGGER = (0.27, -14.4), (0.30, -10.4)
PLATE_BACK = -2.0               # the plate is drawn up to its highest line

LEFT_STICK, RIGHT_STICK = (-39.59, 19.74), (17.72, -1.19)
CAP_R, DISH_R = 8.48, 6.25      # a stick's ring and the dish inside it
KNURL_STEP, DISH_STEP = 0.07, -0.16   # how far the grooves and the dish are from a stick's color in a colorway
HOLE_R, COLLAR_R, FOOT_R = 9.45, 12.7, 13.6     # the well, the flat ring around it, its slope
NECK_R = 3.2                    # the stem under the cap
DPAD_TOP = -17                  # the cross lies in front of this depth, its foot behind it
DPAD_GAP = 1.3                  # the hole around it
CAPTURE_R = 2.07                # the shallow circle in the Capture button

REAR_SCALE = 1.12               # the rear buttons beside the grips
REAR_GAP = 4.2                  # between a rear button and the grip
REAR_NAME = 4.3                 # height of their names
REAR_BOLD, REAR_APART = 0.25, 0.4     # their strokes' added weight, and the gap between two letters
GL_TURN, GR_TURN = 46.3, -45.5  # the names run along their buttons, this far off level

# The plain colors of the regions, as they are on the real controller. The
# logo is black, and black is drawn as dark as a region's color goes.
BLACK, GRAY, PRINT = (33, 34, 38), (204, 205, 209), (212, 212, 212)
COLORS = {"shell": BLACK, "grips": BLACK, "buttons": BLACK, "dpad": (33, 35, 38), "small": BLACK, "guide": BLACK,
          "middle": GRAY, "bumpers": GRAY, "triggers": GRAY, "sticks": (207, 208, 214), "letterA": PRINT,
          "letterB": PRINT, "letterX": PRINT, "letterY": PRINT, "arrows": PRINT, "mark": (0, 0, 0)}

# The top of a button catches more light than the shell around it. It is the
# same plastic.
KEY = (70, 71, 77)
# The plate, the bumpers, the triggers and the feet of the sticks are light
# gray on this controller.
LIGHT = (205, 206, 210)
LIGHT_FRONT = (184, 185, 190)
LIGHT_BACK = (163, 164, 169)
DOME = (172, 173, 178)

# The regions of the controls. Those of the letters are named after their
# places: letterA is the lowest and letterB the one on the right, where this
# controller has a B and an A.
CONTROLS = {"B1": "buttons", "B2": "buttons", "B3": "buttons", "B4": "buttons", "Special": "guide",
            "Back": "small", "Start": "small", "Capture": "small", "CButton": "small"}
LETTERS = {"B1": "letterB", "B2": "letterA", "B3": "letterY", "B4": "letterX"}
DPAD = ("DPadUp", "DPadDown", "DPadLeft", "DPadRight")


def tone(region, color):
    """One of the flat tones as a paint of a region: the step that leads to
    it from the region's plain color."""
    return art.Tone(region, art.step_of(color, COLORS[region]))


def ink(region):
    """The outline of a part that is light gray on this controller. It is as
    dark as the others, and a step of the part's color in a colorway."""
    return art.drawn(region, art.INK, art.INK_STEP)


# ----------------------------------------------------------------------
#  Parts of a mesh
# ----------------------------------------------------------------------

def shells():
    """The three shells of the body, each a set of triangles over the same
    points: the housing with the grips, the faceplate and the light plate on
    the top. They are the widest loose pieces of the mesh, in that order."""
    points, faces = art.mesh(MESHES, "MainBody")
    weld = np.unique(np.round(points, 3), axis=0, return_inverse=True)[1].reshape(-1)
    t = weld[faces]
    a, b = t[:, [0, 1]].ravel(), t[:, [1, 2]].ravel()
    links = coo_matrix((np.ones(len(a)), (a, b)), shape=(weld.max() + 1,) * 2)
    piece = connected_components(links, directed=False)[1][t[:, 0]]
    wide = [np.ptp(points[faces[piece == i], 0]) for i in range(piece.max() + 1)]
    return points, [faces[piece == i] for i in np.argsort(wide)[::-1][:3]]


def some(points, faces):
    """A set of triangles with the points it uses and no others."""
    own, faces = np.unique(faces, return_inverse=True)
    return points[own], faces.reshape(-1, 3)


def sign_of(points, faces, project=art.straight):
    """A sign with all its pieces and holes."""
    points, faces = some(points, faces)
    shape = art.union(project(points), faces, art.SIGN_FINE)
    return art.smooth(shape, 0.03, corner=30, reach=0.2, step=0.02)


def sunken(name, project=art.straight):
    """A sign that is sunk into a button. The texture paints it darker than
    the button's face."""
    uv, corners = [], []
    with open(os.path.join(MESHES, name + ".obj")) as src:
        for line in src:
            if line.startswith("vt "):
                uv.append([float(t) for t in line.split()[1:3]])
            elif line.startswith("f "):
                c = [int(t.split("/")[1]) - 1 for t in line.split()[1:]]
                corners += [(c[0], c[i], c[i + 1]) for i in range(1, len(c) - 1)]
    texture = cv2.imread(os.path.join(MESHES, "Switch2Pro_Diffuse.jpg"), cv2.IMREAD_GRAYSCALE)
    h, w = texture.shape
    at = np.array(uv)[np.array(corners)].mean(1)
    tone = texture[np.clip(((1 - at[:, 1]) * h).astype(int), 0, h - 1),
                   np.clip((at[:, 0] * w).astype(int), 0, w - 1)]
    points, faces = art.mesh(MESHES, name)
    flat = np.abs(art.normals(points, faces)[:, 1]) > 0.5
    return sign_of(points, faces[flat & (tone < 19)], project)


def logo():
    """The logo on the front. Its mesh holds the signs on the back too."""
    points, faces = art.mesh(MESHES, "Logo")
    return sign_of(points, faces[points[faces][:, :, 1].max(1) < 0])


def rear_name(name, turn):
    """GL or GR, upright and in heavier strokes."""
    shape = affinity.rotate(sunken(name, art.face_on), -turn, origin=(0, 0))
    first, second = (p.simplify(0.015).buffer(REAR_BOLD, join_style="mitre")
                     for p in sorted(shape.geoms, key=lambda p: p.bounds[0]))
    second = affinity.translate(second, first.bounds[2] + REAR_APART - second.bounds[0])
    return unary_union([first, second])


# ----------------------------------------------------------------------
#  Tones
# ----------------------------------------------------------------------

def course(region, keep, sigma):
    """The part of a region's edge that runs inside of the area `keep`, as
    one calm line that goes straight on at both ends."""
    ring = art.even(np.array(region.exterior.coords), 0.1)[:-1]
    free = art.stencil(keep, ring.min(0) - 1, np.ceil(np.ptp(ring, 0) + 2).astype(int) * art.FINE)
    at = ((ring - ring.min(0) + 1) * art.FINE).astype(int)
    free = free[at[:, 1], at[:, 0]]
    ring = np.roll(ring, -int(np.argmin(free)), 0)
    free = np.roll(free, -int(np.argmin(free)))
    cut = np.flatnonzero(np.diff(np.concatenate([[0], free, [0]]).astype(int)))
    begin, end = max(zip(cut[::2], cut[1::2]), key=lambda c: c[1] - c[0])
    run = art.soften(art.even(ring[begin:end], 0.05), sigma / 0.05)
    k = min(40, len(run) // 4)
    first, last = run[0] - run[k], run[-1] - run[-1 - k]
    return LineString([run[0] + 8 * first / np.hypot(*first), *run, run[-1] + 8 * last / np.hypot(*last)])


def toned(area, region, keep, sigma):
    """The part of an area that a region covers, bounded by one calm line."""
    pieces = split(area, course(region, keep, sigma)).geoms
    return unary_union([p for p in pieces if p.intersection(region).area > 0.5 * p.area])


def shell(openings):
    """The body, the faceplate, and on the left half the edge that turns to
    the top or the side and the side of the grip that faces in and down."""
    corner, size = np.array([-76.0, -54.0]), (int(77 * art.FINE), int(105 * art.FINE))
    points, (housing, plate, _) = shells()
    faces = np.concatenate([housing, plate])
    front = np.arange(len(faces)) >= len(housing)
    near = points[faces][:, :, 0].min(1) < 1
    faces, front = faces[near], front[near]
    normal = art.normals(points, faces)
    seen = art.nearest(art.straight(points), points[:, 1], faces, corner, size)

    def region(where):
        return art.solid(art.trace(where.astype(np.uint8), corner, art.FINE))

    # The rim of the audio jack dents the lower edge by a tenth of a
    # millimeter. It is one even line from grip to grip.
    body = region(seen >= 0)
    low = body.intersection(LineString([(-15, -60), (-15, 0)])).bounds[1]
    body = body.difference(box(-15, -60, 1, low)).union(box(-15, low, 1, low + 1))
    # The ends of the grips are the coarsest part of the mesh and take the
    # most smoothing.
    line = art.even(np.array(art.whole(body).exterior.coords), 0.05)[:-1]
    fine, calm = (gaussian_filter1d(line, s / 0.05, axis=0, mode="wrap") for s in (1.4, 3.0))
    share = np.clip((-26 - line[:, 1:]) / 12, 0, 1)
    body = art.whole(Polygon(fine * (1 - share) + calm * share))
    face = art.whole(art.smooth(art.whole(region((seen >= 0) & front[seen])), 1.0))

    # Only the outer surface counts: the openings show the inside, and the
    # two shells are rounded where they meet.
    seam = art.stencil(face.buffer(0.6), corner, size) & ~art.stencil(face.buffer(-0.6), corner, size)
    skin = (seen >= 0) & ~art.stencil(openings.buffer(0.35), corner, size) & ~seam
    x, y, z = np.moveaxis(art.facing(seen, normal, skin, 1.2), 2, 0)
    # Light falls on the edge from above. It runs out to a point where the
    # grip turns under.
    light = y + 0.58 + 0.45 * np.maximum(0, z) + 1.5 * np.minimum(0, z + 0.05) > 0
    dark = 0.8 * x - 0.6 * z > 0.42
    left = box(-100, -100, 0, 100)
    grip, front_half = body.difference(face).intersection(left), face.intersection(left)
    inside = body.buffer(-0.8).intersection(box(-100, -100, -4, 100))
    top = toned(front_half, region(light & skin & front[seen]), face.buffer(-1.0).intersection(inside), 2.0)
    side = toned(grip, region(light & skin & ~front[seen]), inside.difference(face.buffer(1.0)), 3.0)
    under = toned(grip, region(dark & skin & ~front[seen]), inside.difference(face.buffer(1.0)), 3.0)
    return body, face, [top, side], under


def top_plate():
    """The light plate between the bumpers, from behind the faceplate up to
    its own highest line, which is a shallow arc."""
    points, (_, _, plate) = shells()
    edges = plate[:, [0, 1, 1, 2, 2, 0]].reshape(-1, 2)
    a, b = points[edges[:, 0]], points[edges[:, 1]]
    cut = (a[:, 1] < PLATE_BACK) != (b[:, 1] < PLATE_BACK)
    a, b = a[cut], b[cut]
    line = a + (b - a) * ((PLATE_BACK - a[:, 1]) / (b[:, 1] - a[:, 1]))[:, None]
    line = line[(np.abs(line[:, 0]) < 34) & (line[:, 2] > 47)]
    arc = np.polynomial.Polynomial.fit(line[:, 0] ** 2, line[:, 2], 2)
    x = np.linspace(-34, 34, 137)
    high = arc(x ** 2) + RAISED[0] * (PLATE_BACK - RAISED[1])
    return Polygon([(-34, 44), *np.stack([x, high], 1), (34, 44)])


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


# ----------------------------------------------------------------------
#  The picture
# ----------------------------------------------------------------------

def dpad():
    """The cross. It has a wide foot, which lies in the hole around it out of
    sight."""
    shapes = []
    for name in DPAD:
        points, faces = art.mesh(MESHES, name)
        points, faces = some(points, faces[points[faces][:, :, 1].max(1) < DPAD_TOP])
        shapes.append(art.union(art.straight(points), faces))
    return art.solid(art.smooth(unary_union(shapes).buffer(0.3).buffer(-0.3), 0.25))


def rear_button(body):
    """GL, beside the left grip, and the projection that puts it there. It
    shows the face one touches, so the nearest points are the hindmost."""
    shape = art.smooth(art.outline(MESHES, "GL"), 1.3, corner=180)
    middle = shape.envelope.centroid
    shape = affinity.scale(shape, REAR_SCALE, REAR_SCALE, origin=middle)
    while shape.distance(body) < REAR_GAP:
        shape = affinity.translate(shape, -0.02 - 0.5 * max(0, REAR_GAP - shape.distance(body)))
    at = shape.envelope.centroid
    return shape, lambda p: np.stack([(p[:, 0] - middle.x) * REAR_SCALE + at.x, (p[:, 2] - middle.y) * REAR_SCALE + at.y, -p[:, 1]], 1)


def flipped(project):
    """The projection of a part on the right, whose mirror image is drawn on
    the left."""
    def mirrored(p):
        seen = project(p * [-1, 1, 1])
        seen[:, 0] *= -1
        return seen
    return mirrored


def ring(x, y, r, width):
    return art.disc(x, y, r + width / 2).difference(art.disc(x, y, r - width / 2))


def cap(sheet, x, y):
    """A stick from above: the grooved rubber ring and the dished cap."""
    sheet.part(art.disc(x, y, CAP_R), art.drawn("sticks", art.RUBBER), ink=ink("sticks"))
    for r in (7.0, 7.45, 7.9):
        sheet.paint(ring(x, y, r, 0.16), art.drawn("sticks", art.KNURL, KNURL_STEP))
    sheet.part(art.disc(x, y, DISH_R), art.drawn("sticks", art.DISH, DISH_STEP), ink=ink("sticks"))


def build(out_dir):
    """Draw the base and every press picture, and return where each of them
    stands on the base."""
    control = {n: art.outline(MESHES, n) for n in
               ("B1", "B2", "B3", "B4", "Back", "Start", "Special", "Capture", "CButton")}
    cross = dpad()
    hole = cross.buffer(DPAD_GAP)
    body, face, edges, under = shell(unary_union([
        art.disc(*LEFT_STICK, 14.6), art.disc(*RIGHT_STICK, 14.6), hole, *control.values()]))
    plate, bumper = top_plate(), shoulder("L1", *RAISED)
    trigger = shoulder("Shoulder-Left-Trigger", *TRIGGER)
    rear, from_behind = rear_button(body)

    left, low, _, _ = unary_union([body, rear]).buffer(LINE).bounds
    high = trigger.buffer(LINE).bounds[3]
    half, above = (int(np.ceil(v * SCALE)) + MARGIN for v in (-left, high))
    height = above + int(np.ceil(-low * SCALE)) + MARGIN

    def sheet_of():
        return art.Sheet(2 * half, height, (half, above), SCALE, COLORS)

    sheet = sheet_of()
    sheet.part(plate, tone("middle", LIGHT), ink=ink("middle"))
    inside = sheet.part(bumper, tone("bumpers", LIGHT_FRONT), ink=ink("bumpers"))
    sheet.paint(bumper_top(bumper).intersection(inside), tone("bumpers", LIGHT))
    inside = sheet.part(body, tone("grips", art.BODY))
    sheet.paint(unary_union(edges).intersection(inside), tone("grips", art.EDGE))
    sheet.paint(under.intersection(inside), tone("grips", art.DECK))
    sheet.paint(LineString(face.exterior.coords).buffer(art.THIN / 2).intersection(inside), tone("grips", art.SEAM))
    # The faceplate is the shell, with its half of the seam. At the top it
    # reaches the body's edge, and the outline is its own there.
    rim = body.buffer(2 * LINE).difference(body.buffer(-LINE))
    sheet.hand_over(face.union(rim.intersection(face.buffer(2 * LINE))), "grips", "shell")
    sheet.part(rear, tone("small", art.BUMPER))
    sheet.mirror()

    # The player lamps, as square as they are from above.
    for name in ("LED1", "LED2", "LED3", "LED4"):
        points, _ = art.mesh(MESHES, name)
        x, y = art.lifted(*RAISED)(points).mean(0)
        r = np.ptp(points[:, 0]) / 2
        sheet.paint(box(x - r, y - r, x + r, y + r), art.INK)
    for at in (LEFT_STICK, RIGHT_STICK):
        sheet.paint(art.disc(*at, FOOT_R + 0.1), tone("shell", art.SEAM))
        sheet.paint(art.disc(*at, FOOT_R - 0.1), tone("shell", art.EDGE))
        sheet.paint(art.disc(*at, COLLAR_R), tone("shell", art.DECK))
        sheet.part(art.disc(*at, HOLE_R), tone("sticks", DOME), ink=tone("shell", art.INK))
        sheet.part(art.disc(*at, NECK_R), tone("sticks", LIGHT_BACK), art.THIN, ink("sticks"))
    sheet.part(hole, art.WELL, ink=tone("shell", art.INK))
    sheet.part(cross, tone("dpad", KEY))
    for name, shape in control.items():
        sheet.part(shape, tone(CONTROLS[name], KEY))
    for name, region in LETTERS.items():
        sheet.paint(art.sign(MESHES, name + "-Symbol"), art.Tone(region))
    for name in DPAD:
        sheet.paint(art.sign(MESHES, name + "-Symbol"), art.Tone("arrows"))
    for name in ("Back", "Start", "Special", "CButton"):
        sheet.paint(sunken(name), tone(CONTROLS[name], art.INK))
    middle = control["Capture"].envelope.centroid
    sheet.paint(ring(middle.x, middle.y, CAPTURE_R, 0.32), tone("small", art.INK))
    sheet.paint(logo(), art.Tone("mark"))
    for name, turn, at in (("GL", GL_TURN, rear), ("GR", GR_TURN, art.flip(rear))):
        middle = at.envelope.centroid
        sheet.paint(art.place(rear_name(name, turn), middle.x, middle.y, REAR_NAME), tone("small", art.SIGN))
    art.write(os.path.join(out_dir, "NSwitch2Pro_base.png"), sheet.image())

    # What a colorway can change: the base, and below the triggers at rest
    # and the sticks.
    raised = art.lifted(*RAISED)
    parts = [("MainBody", raised, plate), ("L1", raised, bumper), ("R1", raised, art.flip(bumper)),
             ("MainBody", art.straight, body), ("GL", from_behind, rear), ("GR", flipped(from_behind), art.flip(rear)),
             ("LeftStickClick", art.straight, art.disc(*LEFT_STICK, HOLE_R)),
             ("RightStickClick", art.straight, art.disc(*RIGHT_STICK, HOLE_R)),
             *((name, art.straight, cross) for name in DPAD), *((name, art.straight, control[name]) for name in CONTROLS)]
    looks = {}

    def keep(name, drawn, parts):
        """A picture that goes along with the colorway."""
        looks["NSwitch2Pro_" + name] = drawn, art.where_on(drawn, [(MESHES, mesh, project, "body", within)
                                                                   for mesh, project, within in parts]), None

    keep("base", sheet, parts)

    results = []

    def put(name, kind, picture, x, y):
        file = f"NSwitch2Pro_{name}.png"
        art.write(os.path.join(out_dir, file), picture)
        h, w = picture.shape[:2]
        results.append((file, name, kind, x, y, w, h))

    def rest(name, kind, drawn, x, y, mesh, project, within):
        """A part at rest in a picture of its own, and what it shows of the
        model."""
        put(name, kind, drawn.image(), x, y)
        keep(name, drawn, [(mesh, project, within)])

    def pair(left_name, right_name, kind, picture, x, y):
        """A picture on the left and its mirror image on the right."""
        put(left_name, kind, picture, x, y)
        put(right_name, kind, picture[:, ::-1], sheet.width - x - picture.shape[1], y)

    # Each press picture covers its part with the outline, as far as it shows.
    bumper_seen = bumper.buffer(LINE).difference(body.buffer(LINE))
    trigger_seen = trigger.buffer(LINE).difference(bumper.buffer(LINE)).difference(body.buffer(LINE))
    pair("LeftTrigger", "RightTrigger", "Trigger", *sheet.press(art.solid(trigger_seen)))

    # The triggers at rest stand behind everything, in a picture of their
    # own. Most of each is out of sight.
    both = sheet_of()
    both.part(trigger, tone("triggers", LIGHT_BACK), ink=ink("triggers"))
    both.mirror()
    behind = art.lifted(*TRIGGER)
    rest("LeftTriggerBase", "TriggerBase", *both.cut(0, half), "Shoulder-Left-Trigger", behind, trigger)
    rest("RightTriggerBase", "TriggerBase", *both.cut(half), "Shoulder-Right-Trigger", behind, art.flip(trigger))

    for name, mesh in (("ButtonA", "B1"), ("ButtonB", "B2"), ("ButtonX", "B3"), ("ButtonY", "B4")):
        put(name, "Button", *sheet.press(control[mesh].buffer(LINE)))
    # The d-pad is one piece. Each direction is the arm up to the two
    # diagonals through the middle.
    middle = cross.envelope.centroid
    for name, dx, dz in (("DPadUp", 0, 1), ("DPadDown", 0, -1), ("DPadLeft", -1, 0), ("DPadRight", 1, 0)):
        sector = Polygon([(0, 0), (40 * (dx + dz), 40 * (dx + dz)), (40 * (dx - dz), 40 * (dz - dx))])
        sector = affinity.translate(sector, middle.x, middle.y)
        put(name, "Button", *sheet.press(cross.buffer(LINE).intersection(sector)))
    pair("LeftShoulder", "RightShoulder", "Button", *sheet.press(art.solid(bumper_seen)))
    for name, mesh in (("ButtonBack", "Back"), ("ButtonStart", "Start"),
                       ("ButtonGuide", "Special"), ("ButtonShare", "Capture")):
        put(name, "Button", *sheet.press(control[mesh].buffer(LINE)))

    # The sticks at rest stand over their wells. They move, so they are
    # pictures of their own.
    for name, mesh, at in (("LeftThumbRing", "Joystick-Left-Ring", LEFT_STICK), ("RightThumbRing", "Joystick-Right-Ring", RIGHT_STICK)):
        stick = sheet_of()
        cap(stick, *at)
        rest(name, "StickRing", *stick.cut(), mesh, art.straight, art.disc(*at, CAP_R))
    for name, at in (("LeftThumbButton", LEFT_STICK), ("RightThumbButton", RIGHT_STICK)):
        put(name, "StickClick", *sheet.press(art.disc(*at, DISH_R + LINE)))

    put("ButtonC", "Button", *sheet.press(control["CButton"].buffer(LINE)))
    pair("LeftPaddle", "RightPaddle", "Button", *sheet.press(rear.buffer(LINE)))
    art.keep(out_dir, looks, COLORS)
    return {"base_width": sheet.width, "base_height": sheet.height, "results": results}
