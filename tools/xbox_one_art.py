"""Draw the Xbox One S controller's 2D art.

PadForge has no 3D model of this controller (model 1708), and its 3D view
shows the one of the Series X|S. Their grips, sticks, buttons and triggers
have the same shapes in the same places. So this picture is drawn from that
model with the means of xbox_series_art.py, and it takes its places from the
same atlas. Every colorway of the Series controller shows on it too.

What differs is drawn from numbers. They were measured on Microsoft's pictures
of four controllers (Gray and Green, Sport Red, Sport Blue, Phantom Black),
with a camera fitted to the sticks and the buttons, and in millimeters of the
model seen straight from the front:

  - The sides stand out further above the grips, and the shoulders have a
    corner.
  - The shell's upper edge turns up into a band that runs down around the Xbox
    button as one field.
  - The bumpers are larger, a gap parts them from the piece between them, and
    the Pair button has a small Xbox logo on its other side.
  - The directional pad is a plain cross in a shallow round recess.
  - The openings of the sticks are wider and have a flat collar.
  - There is no Share button, and the triggers have no dots.

The first look is the white controller, which has glossy black bumpers and
triggers. A colorway's file starts from Carbon Black, so those are the plain
colors that go into look.json.

tools/overlay_positions.py imports this and writes XboxOneSLayout from what
build() returns. Rerunning rewrites every XB1_* file it draws.
"""
import os
import sys

import numpy as np
from scipy.interpolate import splev, splprep
from shapely import affinity, transform
from shapely.geometry import LineString, Polygon, box
from shapely.ops import unary_union

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import flat_art as art  # noqa: E402
import xbox_series_art as series  # noqa: E402
from xbox_series_art import LIT, OUTLINE, SEAM, SHADE, crescent, cut, mesh, rim  # noqa: E402

# How much further out the sides stand than the model's: at which height, and
# by how much.
WIDER = (-25, -20, -15, -10, -5, 5, 10, 15, 20, 25, 30, 34), (0, 0.05, 0.35, 0.7, 0.85, 1.0, 1.1, 1.2, 1.4, 1.55, 1.8, 2.22)
LIGHT = (-35, -25, -15, 0, 10, 20, 30, 37.4), (0.1, 2.2, 3.4, 4.0, 3.8, 3.0, 1.7, 0.1)     # the width of their light edge

# The left half of the lines on the shell, from the shoulder to the middle:
# its upper edge, the crease under the band that turns up, and the upper edge
# of a bumper in the raised view.
EDGE = ((-63.72, 26), (-62.95, 28), (-62.17, 30), (-61.45, 32), (-60.73, 34), (-59.9, 36.2), (-59.1, 37.4), (-57.8, 38.3),
        (-54.3, 40.6), (-49.5, 43.2), (-44.9, 44.8), (-39.9, 46.3), (-34.9, 47.3), (-30.3, 47.85), (-28, 47.5), (-25.7, 46.8),
        (-23.8, 46.2), (-21.8, 45.93), (-19, 45.9), (-14, 45.9), (-9, 45.9), (-4, 45.9), (0, 45.9))
CREASE = ((-59.1, 37.0), (-58, 37.6), (-49.5, 41.7), (-44.9, 43.4), (-39.9, 44.8), (-34.9, 45.3), (-31.1, 45.3), (-29.2, 44.8),
          (-27.2, 43.4), (-24.9, 41.3), (-21.8, 37.8), (-18, 33.4), (-15.7, 31.3), (-12.6, 30.3), (-10, 30.2), (-7, 30.2),
          (-3.5, 30.2), (0, 30.2))
BUMPER = ((-54.3, 36), (-54.3, 41.2), (-53.4, 46.4), (-52.2, 48.3), (-50.7, 49.75), (-48, 51.35), (-44.9, 52.65), (-41, 53.45),
          (-37.2, 54.0), (-33.4, 54.55), (-30.3, 54.9), (-28, 54.6), (-26.1, 53.8), (-24.2, 52.75), (-22.6, 52.2), (-21.1, 52.15))
TOP = (-54.3, -45, -30, -21.1), (1.6, 2.4, 2.8, 3.5)    # how deep the bumper's top reaches down from there

GAP, DECK = 21.1, 52.15         # where a bumper ends, and the upper edge of the piece between the two
UP = 1.23, 1.05, 0.9            # how much higher that piece, the bumpers and the triggers stand than the model's
PAIR = (-11.55, 50.7), (2.57, 0.82)             # the Pair button, its middle and its half width and height
LOGO = (-16.37, 50.7), (1.04, 0.42)             # the Xbox logo beside it

HOLE_R, COLLAR_R = 9.5, 10.95   # a stick's opening and the collar around it
ARM, ARM_R, GAP_LINE = 4.1, 12.1, 0.6           # half an arm's width, where the arms end, and the gap around the cross
RECESS_R = 12.9                 # the recess it lies in
BEVEL = 0.65                    # its rounded edge
INWARD = 0.87                   # how far from its middle it shows a print, so that the cross in a picture of the front ends outside of it

# The real colors of the white controller.
BLACK = (40, 40, 42)
WHITE_ONE = {**series.ROBOT, "middle": BLACK, "bumpers": BLACK, "triggers": BLACK, "signs": (62, 63, 70)}


def wider(at):
    """Where a point of the model's body lies on this controller."""
    out = np.interp(at[:, 1], *WIDER) * np.clip((np.abs(at[:, 0]) - 40) / 15, 0, 1)
    return at + np.stack([np.sign(at[:, 0]) * out, np.zeros(len(at))], 1)


def front(p):
    """The view of the body, seen straight from the front."""
    return wider(art.straight(p))


def waves(p):
    """The view of the sign beside the Pair button."""
    return series.waves(p) + [0, UP[0]]


def pad(p):
    """The view of the model's round pad that the cross takes its places of."""
    return series.DPAD + (art.straight(p) - series.DPAD) / INWARD


def line(points, off=0.06):
    """A smooth line along points of the left half, and along their mirror
    images where it ends in the middle. It passes them at about `off`, as
    closely as they were measured, and stays level where the last ones are."""
    points = np.array(points, float)
    if points[-1, 0] == 0:
        points = np.concatenate([points, points[-2::-1] * [-1, 1]])
    level = np.abs(points[:, 1] - points[len(points) // 2, 1]) < 0.01
    return np.stack(splev(np.linspace(0, 1, 4000), splprep(points.T, w=np.where(level, 8, 1) / off, s=len(points))[0]), 1)


def over(points, high=100):
    """All that lies over a line."""
    return Polygon([(points[0][0], high), *points, (points[-1][0], high)])


def shell():
    """The body, the front shell on it, and on the front shell the light edge
    of its left side, the one that faces down and the field that turns up."""
    control = [art.disc(*series.LEFT_STICK, 15), art.disc(*series.RIGHT_STICK, 15), art.disc(*series.DPAD, 13)]
    body, face, _, under = series.shell(unary_union(control))
    low = EDGE[0][1]
    shoulders = Polygon([*line(EDGE), (-EDGE[0][0], low - 1), (EDGE[0][0], low - 1)])

    def fitted(shape):
        sides = transform(shape, wider).intersection(box(-100, -100, 100, low))
        return art.whole(art.smooth(art.whole(unary_union([sides, shoulders])), 0.9))

    body, face = fitted(body), fitted(face)
    field = face.intersection(over(line(CREASE)))
    heights = np.arange(LIGHT[0][0], LIGHT[0][-1], 0.25)
    outer = np.array([body.intersection(box(-100, z, 0, z + 0.02)).bounds[0] for z in heights])
    inner = art.soften(np.stack([outer + np.interp(heights, *LIGHT), heights], 1), 12)
    lit = Polygon([(-100, heights[0]), *inner, (-100, heights[-1])]).intersection(face)
    return body, face, lit, transform(under, wider), field


def bumper():
    """A bumper in the raised view, and the top of it."""
    edge = line(BUMPER)
    shape = Polygon([*edge, (-GAP, 36)])
    lower = edge - np.stack([np.zeros(len(edge)), np.interp(edge[:, 0], *TOP)], 1)
    lower = lower[np.argmax(edge[:, 1] > 46):]
    return shape, shape.intersection(over(art.soften(art.even(lower, 0.05), 20)))


def cross(arm, r):
    """The cross of the directional pad, `arm` to each side of its middle and
    ending on a circle."""
    shape = unary_union([box(-arm, -20, arm, 20), box(-20, -arm, 20, arm)]).intersection(art.disc(0, 0, r))
    shape = shape.buffer(-1.0).buffer(1.0).buffer(0.5).buffer(-0.5)
    return affinity.translate(shape, *series.DPAD)


def draw_pad(sheet):
    """The recess and the cross in it, whose rounded edge takes the light on
    one side. Returns the cross."""
    x, y = series.DPAD
    sheet.paint(art.disc(x, y, RECESS_R + 0.12), art.Tone("shell", -0.22))
    sheet.paint(art.disc(x, y, RECESS_R - 0.12), art.Tone("shell", -0.05))
    sheet.paint(crescent(x, y, RECESS_R - 0.12, -1, 1.5), art.Tone("shell", LIT))
    shape = cross(ARM, ARM_R)
    inside = sheet.part(shape, art.Tone("dpad"), GAP_LINE)
    for dx, dy, step in ((0, 1, -0.12), (1, 0, 0.06), (0, -1, 0.12), (-1, 0, 0.2)):
        sheet.paint(inside.difference(affinity.translate(inside, dx * BEVEL, dy * BEVEL)), art.Tone("dpad", step))
    top = inside.buffer(-BEVEL)
    sheet.paint(top, art.Tone("dpad"))
    sheet.paint(top.intersection(box(x - 20, y - 20, x - ARM, y + 20)), art.Tone("dpad", 0.05))
    sheet.paint(top.intersection(box(x + ARM, y - 20, x + 20, y + 20)), art.Tone("dpad", -0.07))
    return shape


def draw_upper(sheet, left, top):
    """What stands over the shell's upper edge: the piece between the bumpers
    with the Pair button and its two signs, and the bumpers."""
    plate = box(-GAP, 36, GAP, DECK)
    inside = sheet.part(plate, art.Tone("middle", -0.04))
    sheet.paint(box(-GAP, DECK - TOP[1][-1], GAP, 100).intersection(inside), art.Tone("middle", LIT))
    button = affinity.scale(art.disc(0, 0, 1), *PAIR[1], origin=(0, 0))
    sheet.part(affinity.translate(button, *PAIR[0]), art.Tone("middle", LIT), art.THIN)
    sign = art.Tone("signs", 0, series.WAVES[0], ("middle", series.WAVES[1]))
    sheet.paint(cut("Decal", waves, "signs", lambda c: (c[:, 1] < -12) & (c[:, 2] > 47)), sign)
    sphere = art.outline(series.MESHES, "Special")
    logo = sphere.difference(cut("Decal-Special", art.straight, "guide"))
    (x, y), r = sphere.centroid.coords[0], (sphere.bounds[2] - sphere.bounds[0]) / 2
    logo = affinity.scale(logo, LOGO[1][0] / r, LOGO[1][1] / r, origin=(x, y))
    sheet.paint(affinity.translate(logo, LOGO[0][0] - x, LOGO[0][1] - y), sign)
    for side in (lambda s: s, art.flip):
        inside = sheet.part(side(left), art.Tone("bumpers", -0.04))
        sheet.paint(side(top).intersection(inside), art.Tone("bumpers", LIT))
    return plate


def build(out_dir):
    """Draw the base and every other picture, and return where each of them
    stands on the base."""
    control = {n: art.outline(series.MESHES, n) for n in ("B1", "B2", "B3", "B4", "Back", "Start", "Special")}
    body, face, lit, under, field = shell()
    left, top = bumper()
    trigger = series.tucked(series.shoulder("Shoulder-Left-Trigger"), *series.TRIGGER_TURN)
    away = series.turned("Shoulder-Left-Trigger", trigger, lambda x, y, z: x < -0.45, 1.0)
    trigger, away = (affinity.translate(shape, 0, UP[2]) for shape in (trigger, away))
    sheet_of = series.canvas(body, trigger, WHITE_ONE)
    sheet = sheet_of()
    plate = draw_upper(sheet, left, top)

    # The body: what shows of its rear, and the front shell.
    inside = sheet.part(body, art.Tone("grips", -0.06))
    edge = np.array(body.exterior.coords)
    tip = abs(edge[np.argmin(edge[:, 1]), 0])
    sheet.paint(box(-tip, -100, tip, 0).intersection(body.buffer(art.LINE / 2)), art.Tone("back", OUTLINE))
    sheet.paint(box(-tip, -100, tip, 0).intersection(inside), art.Tone("back", -0.06))
    sheet.paint(face.intersection(inside), art.Tone("shell"))
    sheet.paint(art.both(lit).intersection(inside), art.Tone("shell", LIT))
    sheet.paint(art.both(under).intersection(inside), art.Tone("shell", SHADE))
    sheet.paint(field.intersection(inside), art.Tone("shell", LIT))
    sheet.paint(LineString(line(CREASE)).buffer(art.THIN / 2).intersection(inside), art.Tone("shell", -0.22))
    low = LineString(face.exterior.coords).buffer(art.THIN / 2).intersection(box(-100, -100, 100, EDGE[0][1]))
    sheet.paint(low.intersection(inside), art.Tone("shell", SEAM))

    # The sticks' wells. The dome that closes one is part of its stick.
    for at in (series.LEFT_STICK, series.RIGHT_STICK):
        sheet.paint(crescent(*at, series.FOOT_R, 1, 1.5), art.Tone("shell", LIT))
        sheet.paint(crescent(*at, series.FOOT_R, -1, 1.7), art.Tone("shell", SHADE))
        sheet.paint(art.disc(*at, COLLAR_R), art.Tone("shell", -0.22))
        sheet.paint(art.disc(*at, COLLAR_R - 0.24), art.Tone("shell", LIT))
        sheet.paint(art.disc(*at, HOLE_R), art.Tone("shell", OUTLINE))
        sheet.paint(art.disc(*at, HOLE_R - 0.3), art.Tone("sticks", -0.2))
        sheet.paint(art.disc(*at, series.NECK_R), art.Tone("sticks", -0.42))
    arms = draw_pad(sheet)
    small = series.draw_buttons(sheet, control)

    upper = [art.lifted(*series.RAISED, up) for up in UP]
    at = art.where_on(sheet, [
        mesh("MainBody", upper[0], plate), mesh("L1", upper[1], left), mesh("R1", upper[1], art.flip(left)),
        mesh("MainBody", front, body),
        mesh("LeftStickClick", within=art.disc(*series.LEFT_STICK, HOLE_R)),
        mesh("RightStickClick", within=art.disc(*series.RIGHT_STICK, HOLE_R)),
        *map(mesh, ("B1", "B2", "B3", "B4", "Back", "Start", "Special")), *(mesh(n, pad, arms) for n in series.PAD)])
    # The model has a hole for the Share button and one for its round pad.
    series.close(sheet, at, art.outline(series.MESHES, "Share").buffer(0.6))
    series.close(sheet, at, art.disc(*series.DPAD, RECESS_R).difference(arms.buffer(GAP_LINE / 2)))
    signs = art.where_on(sheet, [mesh("Decal", waves, plate, "signs"), mesh("Decal-Special", kind="signs"),
                                 *(mesh("Decal", view, button, "signs") for view, button in small.values())])

    def paint_trigger(rest, side):
        inside = rest.part(side(trigger), art.Tone("triggers"))
        rest.paint(side(away).intersection(inside), art.Tone("triggers", SHADE))

    return series.write_all(out_dir, "XB1_", "XB1_S_base", sheet_of, (sheet, at, signs), control, arms,
                            body, left, trigger, paint_trigger, upper[2])
