"""Flat pictures of controllers, drawn from their 3D models.

The art scripts beside this one (steam_controller_2026_art.py is the first)
take every outline of a picture from the controller's meshes under
PadForge.App/3DModels and paint it in a few flat tones. This module holds
what they share, so the pictures look like one family: reading a mesh,
looking at it from a side, turning it into clean outlines, telling which way
a surface faces, painting, the press look, the tones and the line widths.

Units are millimeters, x to the right, y to the back and z up, as in the
meshes. `folder` is a model's mesh folder. `scale` is how many canvas pixels
a millimeter takes.

Outlines. A part's outline is the union of its projected triangles, painted
onto a fine raster, traced and smoothed into a curve. Corners stay corners.

Painting. Every shape is measured at 8x and laid over the ones before it.
A part is its outline, half of it outside of the shape, and its tone inside
that. The outline of a part in a fixed color is INK, and that of a part in a
Tone is a dark step of the same region, so it is soft on a white controller.

Colorways. A paint is an RGB tuple, which every colorway keeps, or a Tone:
the color of a region of the controller, a step lighter or darker. A sheet
that knows the regions' plain colors remembers which paints each pixel is
made of. PadForge puts the picture together in any colorway from that
(Common/Shells/FlatPicture.cs), and where_on() tells it which place of the
model's atlas a pixel shows, so that the art and the prints of a colorway
land where they are on the model. keep() writes the files:

    NAME.map.png     red and green the two strongest paints of a pixel,
                     blue the share of the first of the two, alpha how much
                     of the pixel is covered
    NAME.at.png      16 bits each: red and green the place on the model's
                     atlas in 8191sts of its width and height, blue the
                     number of the region there (REGIONS), or 0 where the
                     pixel shows nothing of it. The layout picture of a
                     colorway is read there
    NAME.on.png      the same for the place on the model as one looks
                     straight at its front, from the left edge of the body
                     to the right one and from its top to its bottom. The
                     front and the back picture are read there. For a
                     controller without an atlas blue is ANY
    NAME.signs.png   the same for the picture of the signs, where a sign
                     lies over the atlas
    look.json        the paints of every picture and the plain colors. A
                     paint with a "plain" of its own has that color where the
                     colorway gives its region none. One with a "dark" has
                     that one instead where the colorway also makes the
                     region it stands "on" light

A color is lifted before it is drawn (see lift), so that a black controller
is the charcoal the other pictures show and its seams can be seen.
tools/flat_look.py puts a picture together in any colorway, to look at.
"""
import itertools
import json
import os

import cv2
import numpy as np
from scipy.ndimage import distance_transform_edt, gaussian_filter1d
from shapely import affinity
from shapely.geometry import Point, Polygon, box
from shapely.ops import unary_union

HERE = os.path.dirname(os.path.abspath(__file__))
MODELS = os.path.join(os.path.dirname(HERE), "PadForge.App", "3DModels")

FINE = 24                       # raster a surface is read from, px per mm
OUTLINE_FINE = 40               # raster a part's outline is traced from
SIGN_FINE = 120                 # and a sign's
SS = 8                          # a painted shape's edge is measured at 8x

# ----------------------------------------------------------------------
#  Line widths, in millimeters, and tones, as RGB
# ----------------------------------------------------------------------

LINE = 0.52                     # around every part
THIN = 0.26                     # a seam or a crease inside a part

INK = (14, 14, 16)              # the outline of a part in a fixed color
INK_STEP = -0.76                # the step that is INK on a charcoal black part
SEAM = (34, 35, 38)             # a thin line inside a part
BODY = (59, 60, 65)             # a charcoal black shell
EDGE = (74, 75, 81)             # the shell where it turns to the top or the side
DECK = (48, 49, 54)             # a recessed field of the shell
COLLAR = (70, 71, 77)           # the ring a stick's well is set in
WELL = (9, 9, 10)               # the hole a stick stands in
RUBBER = (38, 39, 42)           # a stick's ring
KNURL = (54, 55, 60)            # the knurling on it
DISH = (24, 24, 27)             # the middle of a stick
BUMPER = (43, 44, 48)
BUMPER_TOP = (60, 61, 66)
TRIGGER = (33, 34, 37)
TRIGGER_TOP = (47, 48, 52)
GLOSS = (22, 22, 24)            # a d-pad or a letter button in glossy black
DULL = (40, 41, 45)             # a small button in dull black
PAD = (36, 37, 41)              # a trackpad
PAD_RIM = (58, 59, 64)
SIGN = (212, 212, 212)          # a sign printed in light gray
LAMP = (150, 152, 158)          # a light that is off

# What a pressed control looks like: a ring and a wash in the blue of
# AL2009man's Gamepad-Asset-Pack.
PRESS = (36, 210, 246)
RING_PX = 4
WASH = 128


# ----------------------------------------------------------------------
#  Meshes
# ----------------------------------------------------------------------

def mesh(folder, name):
    """A part's points and triangles."""
    points, faces = [], []
    with open(os.path.join(folder, name + ".obj")) as src:
        for line in src:
            if line.startswith("v "):
                points.append([float(t) for t in line.split()[1:4]])
            elif line.startswith("f "):
                c = [int(t.split("/")[0]) - 1 for t in line.split()[1:]]
                faces += [(c[0], c[i], c[i + 1]) for i in range(1, len(c) - 1)]
    return np.array(points), np.array(faces)


def normals(points, faces):
    """The direction each triangle faces."""
    t = points[faces]
    n = np.cross(t[:, 1] - t[:, 0], t[:, 2] - t[:, 0])
    return n / np.maximum(np.linalg.norm(n, axis=1), 1e-12)[:, None]


# ----------------------------------------------------------------------
#  Projections: points in space to points on the picture
# ----------------------------------------------------------------------

def straight(p):
    """Seen straight from the front."""
    return p[:, [0, 2]]


def lifted(rise, front, up=0.0):
    """Seen from the front, with what lies behind the depth `front` moved up
    by `rise` for each millimeter, which brings the top into view. `up`
    moves all of it."""
    return lambda p: np.stack([p[:, 0], p[:, 2] + rise * (p[:, 1] - front) + up], 1)


def flipped(project):
    """The same view of the part on the right, for a controller whose left
    half is drawn and mirrored."""
    def mirrored(p):
        seen = project(p * [-1, 1, 1])
        seen[:, 0] *= -1
        return seen
    return mirrored


def raised(up, wide=1.0, turn=0.0, at=(0.0, 0.0)):
    """Seen straight from the front and moved up, drawn `wide` times as wide
    and turned by `turn` degrees about the point `at`."""
    c, s = np.cos(np.radians(turn)), np.sin(np.radians(turn))

    def project(p):
        x, z = (p[:, 0] - at[0]) * wide, p[:, 2] - at[1]
        return np.stack([x * c - z * s + at[0], x * s + z * c + at[1] + up], 1)
    return project


def face_on(p):
    """Seen square to a flat part on the back, such as a printed sign, and
    from behind, where it can be read. It stays as upright as it stands on
    the controller. Its middle is the point zero."""
    middle = p.mean(0)
    n = np.linalg.svd(p - middle, full_matrices=False)[2][2]
    up = np.array([0.0, 0.0, 1.0]) - n[2] * n
    up /= np.linalg.norm(up)
    right = np.cross(up, n if n[1] > 0 else -n)
    return np.stack([(p - middle) @ right, (p - middle) @ up], 1)


# ----------------------------------------------------------------------
#  Outlines
# ----------------------------------------------------------------------

def trace(image, corner, res):
    """The shapes on a raster, in millimeters. Row 0 is the lowest. `corner`
    is where the raster begins and `res` its pixels per millimeter."""
    found, tree = cv2.findContours(image, cv2.RETR_CCOMP, cv2.CHAIN_APPROX_NONE)
    shapes = []
    for i, c in enumerate(found):
        if tree[0][i][3] >= 0 or len(c) < 8:
            continue
        holes, k = [], tree[0][i][2]
        while k >= 0:
            if len(found[k]) >= 8:
                holes.append((found[k].reshape(-1, 2) + 0.5) / res + corner)
            k = tree[0][k][0]
        # A trace runs through the middle of the edge pixels, half a pixel
        # inside the shape.
        shape = Polygon((c.reshape(-1, 2) + 0.5) / res + corner, holes).buffer(0.5 / res)
        if shape.area > 0.02:
            shapes.append(shape)
    return unary_union(shapes)


def union(points, faces, res=OUTLINE_FINE):
    """The outline of a set of flat triangles."""
    corner = points.min(0) - 1
    size = np.ceil((points.max(0) + 1 - corner) * res).astype(int)
    image = np.zeros((size[1], size[0]), np.uint8)
    at = np.round(((points - corner) * res - 0.5) * 16).astype(np.int32)
    for t in faces:
        cv2.fillConvexPoly(image, at[t], 255, shift=4)
    return trace(image, corner, res)


def even(pts, step):
    """The same open line with points at an even distance."""
    along = np.concatenate([[0], np.cumsum(np.hypot(*np.diff(pts, axis=0).T))])
    at = np.linspace(0, along[-1], max(4, int(round(along[-1] / step)) + 1))
    return np.stack([np.interp(at, along, pts[:, 0]), np.interp(at, along, pts[:, 1])], 1)


def soften(run, s):
    """Smooth an open line of even points, with `s` of them as the measure,
    and keep both of its ends. It is turned over at the ends for that, so
    the smoothing finds the same line going on."""
    k = min(len(run) - 1, int(4 * s) + 1)
    long = np.concatenate([2 * run[0] - run[k:0:-1], run, 2 * run[-1] - run[-2:-k - 2:-1]])
    return gaussian_filter1d(long, s, axis=0, mode="nearest")[k:k + len(run)]


def curve(ring, sigma, corner=38, reach=0.9, step=0.05):
    """Smooth one closed outline into a curve and keep its corners. A corner
    is where the outline turns by more than `corner` degrees within `reach`
    millimeters to either side."""
    pts = even(np.array(ring), step)[:-1]
    n, r = len(pts), max(2, int(round(reach / step)))
    a, b = pts - np.roll(pts, r, 0), np.roll(pts, -r, 0) - pts
    turn = np.degrees(np.abs(np.arctan2(a[:, 0] * b[:, 1] - a[:, 1] * b[:, 0], (a * b).sum(1))))
    around = np.max([np.roll(turn, k) for k in range(-r, r + 1)], 0)
    corners = []
    for i in np.nonzero((turn > corner) & (turn >= around))[0]:
        if not corners or i - corners[-1] > r:
            corners.append(i)
    if not corners:
        return gaussian_filter1d(pts, sigma / step, axis=0, mode="wrap")
    out = []
    for i, c in enumerate(corners):
        m = (corners[(i + 1) % len(corners)] - c) % n or n
        out.append(soften(pts[(c + np.arange(m + 1)) % n], sigma / step)[:-1])
    return np.concatenate(out)


def smooth(shape, sigma, corner=38, reach=0.9, step=0.05):
    """curve() for every ring of a shape."""
    shapes = [Polygon(curve(p.exterior.coords, sigma, corner, reach, step),
                      [curve(h.coords, sigma, corner, reach, step) for h in p.interiors]).buffer(0)
              for p in getattr(shape, "geoms", [shape])]
    return unary_union(shapes)


def solid(shape):
    """The largest piece of a shape, its holes filled."""
    return Polygon(max(getattr(shape, "geoms", [shape]), key=lambda p: p.area).exterior)


def outline(folder, name, project=straight, sigma=0.25):
    """A part's outline, as one piece without holes."""
    points, faces = mesh(folder, name)
    return solid(smooth(union(project(points), faces), sigma))


def sign(folder, name, project=straight):
    """A sign with all its pieces and holes."""
    points, faces = mesh(folder, name)
    return smooth(union(project(points), faces, SIGN_FINE), 0.03, corner=30, reach=0.2, step=0.02)


def flip(shape):
    """Left and right swapped."""
    return affinity.scale(shape, -1, 1, origin=(0, 0))


def both(shape):
    """A shape and its mirror image."""
    return unary_union([shape, flip(shape)])


def whole(shape):
    """A shape's left half and the mirror image of it, as one."""
    left = shape.intersection(box(-1000, -1000, 0, 1000))
    return solid(both(left).buffer(0.01).buffer(-0.01))


def disc(x, y, r):
    return Point(x, y).buffer(r, 128)


def place(shape, x, y, height=None):
    """A shape moved so that its middle stands at a point, and scaled to a
    height if one is given."""
    x0, y0, x1, y1 = shape.bounds
    if height:
        k = height / (y1 - y0)
        shape = affinity.scale(shape, k, k, origin=((x0 + x1) / 2, (y0 + y1) / 2))
    return affinity.translate(shape, x - (x0 + x1) / 2, y - (y0 + y1) / 2)


# ----------------------------------------------------------------------
#  Surfaces: what a viewer sees at each pixel of a raster
# ----------------------------------------------------------------------

def nearest(points, depth, faces, corner, size, res=FINE):
    """Which triangle a viewer sees at each pixel, or -1. `points` are
    already projected, `depth` grows away from the viewer, `size` is the
    raster's width and height."""
    w, h = size
    near, seen = np.full(w * h, np.inf), np.full(w * h, -1)
    t, d = ((points - corner) * res)[faces], depth[faces]
    low = np.clip(np.floor(t.min(1) - 0.5).astype(int), 0, (w - 1, h - 1))
    high = np.clip(np.ceil(t.max(1) - 0.5).astype(int), 0, (w - 1, h - 1))
    a, b = t[:, 1] - t[:, 0], t[:, 2] - t[:, 0]
    area = a[:, 0] * b[:, 1] - b[:, 0] * a[:, 1]
    for i in np.nonzero(np.abs(area) > 1e-9)[0]:
        x = np.arange(low[i, 0], high[i, 0] + 1)
        y = np.arange(low[i, 1], high[i, 1] + 1)[:, None]
        (ax, ay), (bx, by), (cx, cy) = t[i] - 0.5
        u = ((bx - x) * (cy - y) - (cx - x) * (by - y)) / area[i]
        v = ((cx - x) * (ay - y) - (ax - x) * (cy - y)) / area[i]
        z = (u * d[i, 0] + v * d[i, 1] + (1 - u - v) * d[i, 2]).ravel()
        at = (y * w + x).ravel()
        hit = ((u >= 0) & (v >= 0) & (u + v <= 1)).ravel() & (z < near[at])
        near[at[hit]], seen[at[hit]] = z[hit], i
    return seen.reshape(h, w)


def facing(seen, normal, where, blur, res=FINE):
    """The direction the surface faces at each pixel, averaged over `blur`
    millimeters of the area `where`, which takes the facets out of it."""
    full = np.zeros((*seen.shape, 3))
    full[where] = normal[seen[where]]
    share = cv2.GaussianBlur(where.astype(float), (0, 0), blur * res)
    out = cv2.GaussianBlur(full, (0, 0), blur * res) / np.maximum(share, 1e-6)[..., None]
    return out / np.maximum(np.linalg.norm(out, axis=2), 1e-9)[..., None]


def stencil(shape, corner, size, res=FINE):
    """Which pixels of a raster a shape covers."""
    image = np.zeros((size[1], size[0]), np.uint8)
    for p in getattr(shape, "geoms", [shape]):
        ring = (np.array(p.exterior.coords) - corner) * res
        cv2.fillPoly(image, [np.round(ring).astype(np.int32)], 1)
    return image > 0


# ----------------------------------------------------------------------
#  Painting
# ----------------------------------------------------------------------

LIFT = 0.184                    # how much lighter black is drawn than it is

# sRGB to the cone responses of OKLab, and those to its lightness and two
# color axes (Bjorn Ottosson, 2020).
_CONES = np.array([[0.4122214708, 0.5363325363, 0.0514459929],
                   [0.2119034982, 0.6806995451, 0.1073969566],
                   [0.0883024619, 0.2817188376, 0.6299787005]])
_LAB = np.array([[0.2104542553, 0.7936177850, -0.0040720468],
                 [1.9779984951, -2.4285922050, 0.4505937099],
                 [0.0259040371, 0.7827717662, -0.8086757660]])


def lift(color):
    """A real color as the flat pictures show it. In OKLab the lightness L
    becomes L + LIFT * (1 - L) ** 2 and the two color axes stay, so white
    stays white and the black of a controller becomes a charcoal. `color`:
    0 to 255, red first, one color or an array of them."""
    c = np.asarray(color, float) / 255
    linear = np.where(c <= 0.04045, c / 12.92, ((c + 0.055) / 1.055) ** 2.4)
    lab = np.cbrt(linear @ _CONES.T) @ _LAB.T
    lab[..., 0] += LIFT * (1 - lab[..., 0]) ** 2
    linear = np.clip((lab @ np.linalg.inv(_LAB).T) ** 3 @ np.linalg.inv(_CONES).T, 0, 1)
    return 255 * np.where(linear <= 0.0031308, linear * 12.92, 1.055 * linear ** (1 / 2.4) - 0.055)


def unlift(color):
    """The real color that lift() turns into `color`, or black for what is
    darker than black is drawn."""
    c = np.asarray(color, float) / 255
    linear = np.where(c <= 0.04045, c / 12.92, ((c + 0.055) / 1.055) ** 2.4)
    lab = np.cbrt(linear @ _CONES.T) @ _LAB.T
    # With x = 1 - L it solves x - LIFT * x ** 2 = 1 - lifted.
    lab[..., 0] = np.maximum(0, 1 - (1 - np.sqrt(1 - 4 * LIFT * (1 - lab[..., 0]))) / (2 * LIFT))
    linear = np.clip((lab @ np.linalg.inv(_LAB).T) ** 3 @ np.linalg.inv(_CONES).T, 0, 1)
    return 255 * np.where(linear <= 0.0031308, linear * 12.92, 1.055 * linear ** (1 / 2.4) - 0.055)


# What is printed on a controller. A colorway can leave it out.
PRINTED = {"signs", "letterA", "letterB", "letterX", "letterY", "mark", "backsigns", "arrows"}


class Tone:
    """A paint that follows the colorway: the color of a region, by its name
    in a colorway's file (ShellRegions.Names), a step lighter above zero and
    darker below it. At 1 it is white, at -1 black. `plain` is the real color
    of a part that differs from the rest of its region, such as each of four
    colored buttons. It counts until a colorway gives the region a color.
    `dark` is for a light sign on a part that a colorway can make as light:
    the region of that part, and the color the sign has on it then."""

    def __init__(self, region, step=0.0, plain=None, dark=None):
        self.region, self.step = region, round(float(step), 4)
        self.plain = None if plain is None else tuple(int(round(c)) for c in plain)
        self.dark = dark
        self.shown = None                   # the exact tone, see drawn()

    def of(self, colors):
        return self.on(lift(self.plain or colors[self.region])) if self.shown is None else self.shown

    def on(self, c):
        """The step on a color that is lifted already."""
        return c + (255 - c) * self.step if self.step >= 0 else c * (1 + self.step)

    def lighter(self, step):
        """The same region, so much lighter or darker than this."""
        return Tone(self.region, self.step + step, self.plain, self.dark)

    def outline(self):
        """The line around a part in this paint."""
        return Tone(self.region, INK_STEP, self.plain) if self.shown is None else drawn(self.region, INK, INK_STEP)


def is_light(color):
    """Whether dark print shows better on a color than light print."""
    return float(np.dot(color, (0.299, 0.587, 0.114))) > 120


def step_of(color, plain):
    """The step that leads from a region's plain color to another tone of
    it, for a picture that was drawn in fixed tones. `color` is the tone as
    it is drawn and `plain` the region's real color."""
    c, p = np.array(color, float), lift(plain)
    return float(((c - p) / (255 - p)).mean()) if c.mean() >= p.mean() else float((c / np.maximum(p, 1) - 1).mean())


def drawn(region, color, step=0.0, dark=None):
    """A paint that comes out as `color` in the controller's own look, and is
    `step` lighter or darker than the region in a colorway that gives the
    region a color. Its plain color is rounded, and the step makes up for
    that, so it can differ a little from the one asked for. `dark` is the
    Tone's."""
    c = np.array(color, float)
    plain = unlift((c - 255 * step) / (1 - step) if step >= 0 else c / (1 + step))
    near = [Tone(region, step_of(c, p), p) for p in itertools.product(*zip(np.floor(plain), np.ceil(plain)))]
    tone = min(near, key=lambda t: np.abs(t.of(None) - c).max() + 60 * abs(t.step - step))
    tone.shown, tone.dark = c, dark
    return tone


class Sheet:
    """A picture that shapes are painted on, one over the other. `origin` is
    the pixel of the point zero. `colors` are the plain colors of the
    regions, by name. A sheet that has them keeps the paints apart."""

    def __init__(self, width, height, origin, scale, colors=None):
        self.width, self.height, self.origin, self.scale = width, height, origin, scale
        self.rgb, self.alpha = np.zeros((height, width, 3)), np.zeros((height, width))
        self.colors, self.paints, self.shares = colors, [], []
        self.beneath = np.full((height, width), -1)

    def share_of(self, color):
        """The plane that holds how much of each pixel a paint makes up."""
        key = (color.region, color.step, color.plain, color.dark) if isinstance(color, Tone) else tuple(int(round(c)) for c in color)
        if key not in self.paints:
            self.paints.append(key)
            self.shares.append(np.zeros((self.height, self.width), np.float32))
        return self.shares[self.paints.index(key)]

    def cover(self, shape):
        """How much of each pixel a shape covers, and the rows and columns
        that holds for."""
        ox, oy = self.origin
        x0, y0, x1, y1 = shape.bounds
        left = max(0, int(x0 * self.scale + ox) - 2)
        right = min(self.width, int(x1 * self.scale + ox) + 3)
        top = max(0, int(oy - y1 * self.scale) - 2)
        bottom = min(self.height, int(oy - y0 * self.scale) + 3)
        big = np.zeros(((bottom - top) * SS, (right - left) * SS), np.uint8)
        for p in getattr(shape, "geoms", [shape]):
            if p.geom_type != "Polygon":
                continue
            rings = []
            for ring in (p.exterior, *p.interiors):
                c = np.array(ring.coords)
                at = np.stack([c[:, 0] * self.scale + ox - left, oy - c[:, 1] * self.scale - top], 1)
                rings.append(np.round((at * SS - 0.5) * 256).astype(np.int32))
            one = np.zeros_like(big)
            cv2.fillPoly(one, rings, 255, shift=8)
            big = np.maximum(big, one)
        small = cv2.resize(big.astype(np.float32), (right - left, bottom - top),
                           interpolation=cv2.INTER_AREA)
        return small / 255.0, (slice(top, bottom), slice(left, right))

    def paint(self, shape, color, fade=None):
        """A shape in one tone. `fade` is for a light that runs out: it takes
        the x and the z of points and gives how strong the tone is there,
        from 0 to 1."""
        if shape.is_empty:
            return
        c, at = self.cover(shape)
        if fade is not None:
            rows, columns = np.mgrid[at]
            c = c * fade((columns + 0.5 - self.origin[0]) / self.scale, (self.origin[1] - rows - 0.5) / self.scale)
        rgb = color.of(self.colors) if isinstance(color, Tone) else np.array(color, float)
        self.rgb[at] = self.rgb[at] * (1 - c)[..., None] + rgb * c[..., None]
        self.alpha[at] = self.alpha[at] * (1 - c) + c
        if self.colors is not None:
            own, number = self.share_of(color), len(self.shares)
            if isinstance(color, Tone) and color.region in PRINTED:
                # What a sign is printed on shows where a colorway leaves the
                # sign out.
                plain = [i for i, p in enumerate(self.paints) if p[0] not in PRINTED]
                if plain:
                    w = np.stack([self.shares[i][at] for i in plain])
                    under = np.where(w.max(0) > 0, np.array(plain)[w.argmax(0)], -1)
                    self.beneath[at] = np.where((c > 0) & (under >= 0), under, self.beneath[at])
            for i in range(number):
                self.shares[i][at] *= 1 - c
            own[at] += c

    def part(self, shape, color, line=LINE, ink=None):
        """A shape in one tone with its outline, which has a dark step of the
        same region unless `ink` is given. Returns the area inside the
        outline, for the tones that go over it."""
        self.paint(shape.buffer(line / 2), ink or (color.outline() if isinstance(color, Tone) else INK))
        inside = shape.buffer(-line / 2)
        self.paint(inside, color)
        return inside

    def hand_over(self, shape, region, other):
        """Inside a shape the paints of a region become the same steps of
        another one. For two regions that look like one surface on the
        controller and share its outline and its tones, such as a faceplate
        and the housing around it."""
        c, at = self.cover(shape)
        for key in [k for k in self.paints if k[0] == region]:
            old, new = Tone(*key), Tone(other, *key[1:])
            mine, its = self.share_of(old)[at], self.share_of(new)[at]
            moved, under = c * mine, self.beneath[at]
            mine -= moved
            its += moved
            self.rgb[at] += moved[..., None] * (new.of(self.colors) - old.of(self.colors))
            under[(under == self.paints.index(key)) & (c > 0.5)] = self.paints.index((other, *key[1:]))

    def mirror(self):
        """The left half, mirrored onto the right one."""
        half = self.width // 2
        self.rgb[:, half:] = self.rgb[:, :half][:, ::-1]
        self.alpha[:, half:] = self.alpha[:, :half][:, ::-1]
        for share in (*self.shares, self.beneath):
            share[:, half:] = share[:, :half][:, ::-1]

    def cut(self, left=0, right=None):
        """What stands between two columns of pixels as a sheet of its own,
        without the empty edges, and the pixel its corner stands at on this
        one. For a part that moves, which is a picture of its own."""
        shown = np.round(255 * self.alpha[:, left:right]) > 0
        rows, columns = np.nonzero(shown.any(1))[0], np.nonzero(shown.any(0))[0]
        x, y = left + int(columns[0]), int(rows[0])
        at = slice(y, int(rows[-1]) + 1), slice(x, left + int(columns[-1]) + 1)
        one = Sheet(at[1].stop - x, at[0].stop - y, (self.origin[0] - x, self.origin[1] - y), self.scale, self.colors)
        one.rgb, one.alpha, one.beneath = self.rgb[at], self.alpha[at], self.beneath[at]
        one.paints, one.shares = list(self.paints), [share[at] for share in self.shares]
        return one, x, y

    def image(self):
        """The picture as OpenCV writes it, blue first and with alpha."""
        a = np.maximum(self.alpha, 1e-9)[..., None]
        out = np.dstack([(self.rgb / a)[..., ::-1], self.alpha * 255])
        out[self.alpha <= 0] = 0
        return np.clip(np.round(out), 0, 255).astype(np.uint8)

    def maps(self):
        """The paints of each pixel as NAME.map.png holds them, blue first
        as OpenCV writes it. Where three paints meet in one pixel the
        weakest is left out. Under a sign the second paint is what the sign
        is printed on, also where its share is nothing, and where two paints
        of signs meet the stronger one stands for both."""
        out = np.zeros((self.height, self.width, 4), np.uint8)
        printed = np.array([p[0] in PRINTED for p in self.paints])
        for top in range(0, self.height, 64):
            w = np.stack([share[top:top + 64] for share in self.shares])
            order = np.argsort(-w, axis=0, kind="stable")[:2] if len(w) > 1 else np.zeros((2, *w.shape[1:]), int)
            first = np.take_along_axis(w, order[:1], 0)[0]
            second = np.take_along_axis(w, order[1:], 0)[0] if len(w) > 1 else np.zeros_like(first)
            row, beneath = out[top:top + 64], self.beneath[top:top + 64]
            sign = printed[order[0]] & (beneath >= 0)
            both = sign & printed[order[1]] & (second >= 1 / 255)
            under = np.take_along_axis(w, np.maximum(beneath, 0)[None], 0)[0]
            first, second = np.where(both, first + second, first), np.where(both, under, second)
            sign &= both | (second < 1 / 255)
            row[..., 2], row[..., 1] = order[0], np.where(sign, beneath, order[1])
            row[..., 0] = np.round(255 * first / np.maximum(first + second, 1e-6))
            row[..., 3] = np.round(255 * np.clip(w.sum(0), 0, 1))
        out[out[..., 3] == 0] = 0
        return out

    def press(self, shape):
        """The press picture of a shape on this sheet, a ring at full
        strength and a wash inside it, and the pixel its corner stands at."""
        outer, at = self.cover(shape)
        inner = np.zeros((self.height, self.width), np.float32)
        within = shape.buffer(-RING_PX / self.scale)
        if not within.is_empty:
            c, where = self.cover(within)
            inner[where] = c
        out = np.zeros((*outer.shape, 4), np.uint8)
        out[..., :3] = PRESS[::-1]
        out[..., 3] = np.round(255 * outer - (255 - WASH) * np.minimum(inner[at], outer))
        return crop(out, at[1].start, at[0].start)


# What a place that where_on() gives lies on.
ATLASES = {"body": 1, "signs": 2, "clear": 3, "sticks": 4, "front": 5}
PLACES = 8191                   # the steps a place is held in

# The regions by the numbers a model's Regions.png holds (ShellRegions.Names).
REGIONS = ("", "shell", "back", "middle", "buttons", "dpad", "sticks", "bumpers", "triggers", "touchpad", "small", "guide",
           "grips", "rings", "signs", "letterA", "letterB", "letterX", "letterY", "mark", "backsigns", "arrows", "mute", "lightstrip")
ANY = 31                        # a place without an atlas: whichever region it is painted as
REACH = 1.2                     # how far an outline can lie beside its part, in mm


def corners(folder, name):
    """A part's points, its triangles and the atlas coordinates of each
    triangle's three corners, v from the top as in the picture."""
    points, uvs, faces, marks = [], [], [], []
    with open(os.path.join(folder, name + ".obj")) as src:
        for line in src:
            if line.startswith("v "):
                points.append([float(t) for t in line.split()[1:4]])
            elif line.startswith("vt "):
                uvs.append([float(t) for t in line.split()[1:3]])
            elif line.startswith("f "):
                c = [t.split("/") for t in line.split()[1:]]
                for i in range(1, len(c) - 1):
                    faces.append([int(c[k][0]) - 1 for k in (0, i, i + 1)])
                    marks.append([int(c[k][1]) - 1 for k in (0, i, i + 1)])
    uv = np.array(uvs)[np.array(marks)]
    uv[..., 1] = 1 - uv[..., 1]
    return np.array(points), np.array(faces), uv


def front_of(folder):
    """A model's folder and the box a colorway's front picture is cut to,
    (x0, z0, x1, z1), as where_on() takes them for the atlas "front". It is
    the box of MainBody, and of MainBodyBack with it where the body is two
    parts, as in ShellAtlasMap.FrameOf."""
    p = np.concatenate([mesh(folder, name)[0] for name in ("MainBody", "MainBodyBack") if os.path.exists(os.path.join(folder, name + ".obj"))])[:, [0, 2]]
    return folder, (*p.min(0), *p.max(0))


def regions_of(folder, atlas):
    """The picture that tells the region of each texel of a model's atlas, or
    None. The folder Shell lies beside the meshes, or beside their folder
    where a model has one for each of its first looks. The DualSense Edge
    alone has its clear parts and its sticks on atlases of their own."""
    name = {"body": "Regions.png", "signs": "DecalRegions.png", "clear": "TransRegions.png", "sticks": "StickRegions.png"}.get(atlas)
    for d in (folder, os.path.dirname(folder)) if name else ():
        if os.path.exists(os.path.join(d, "Shell", name)):
            return cv2.imread(os.path.join(d, "Shell", name), cv2.IMREAD_GRAYSCALE)
    return None


def where_on(sheet, parts, res=2):
    """What each pixel of a picture shows of the model, as keep() takes it:
    the atlas (ATLASES), the place on it, down and across, the place on the
    front, down and across, and the region there. `parts` lists what the
    picture is made of in the order it was painted: (folder, name, project,
    atlas, within). `project` is the one the part was drawn with and
    `within` the shape it was drawn in, or None. A projection may give a
    third column, how far from the viewer a point lies, for a part that is
    seen from behind. A part covers the ones before it. The atlas "signs" is
    the picture of the signs, for a list of its own. Where the signs are
    printed into the body's atlas, name the parts of the body there. The
    atlas "front" is for a controller without an atlas: then `folder` is
    what front_of() gives. The name can be None there for a projection that
    takes no account of the depth, such as straight(): the place of each
    pixel in `within` follows from the projection alone."""
    out = np.zeros((sheet.height, sheet.width, 6), np.uint16)
    ox, oy = sheet.origin
    boxes, regions = {}, {}
    for folder, name, project, atlas, within in parts:
        if atlas == "front":
            folder, box_ = folder
        else:
            if folder not in boxes:
                boxes[folder] = front_of(folder)[1]
            if (folder, atlas) not in regions:
                regions[folder, atlas] = regions_of(folder, atlas)
            box_ = boxes[folder]
        x0, z0, x1, z1 = box_
        front = lambda x, z: np.round(np.clip(np.stack([(z1 - z) / (z1 - z0), (x - x0) / (x1 - x0)], 1), 0, 1) * PLACES)
        if name is None:
            c, at = sheet.cover(within)
            at = np.argwhere(c > 0) + [at[0].start, at[1].start]
            zero, x, z = project(np.array([[0.0, 0, 0], [1, 0, 0], [0, 0, 1]]))
            p = ((at[:, ::-1] + 0.5 - [ox, oy]) / sheet.scale * [1, -1] - zero) @ np.linalg.inv([x - zero, z - zero])
            out[at[:, 0], at[:, 1], 0], out[at[:, 0], at[:, 1], 5] = ATLASES[atlas], ANY
            out[at[:, 0], at[:, 1], 3:5] = front(p[:, 0], p[:, 1])
            continue
        points, faces, uv = corners(folder, name) if atlas != "front" else (*mesh(folder, name), None)
        flat = project(points)
        depth = flat[:, 2] if flat.shape[1] > 2 else points[:, 1]
        flat = flat[:, :2] * sheet.scale * [1, -1] + [ox, oy]
        size = (sheet.width, sheet.height)
        seen = nearest(flat, depth, faces, np.zeros(2), size, 1)
        at = np.argwhere(seen >= 0)
        if within is not None:
            c, place_ = sheet.cover(within)
            inside = np.zeros((sheet.height, sheet.width), bool)
            inside[place_] = c > 0.02
            at = at[inside[at[:, 0], at[:, 1]]]
        if not len(at):
            continue
        t = seen[at[:, 0], at[:, 1]]
        p = flat[faces[t]]
        q = at[:, ::-1] + 0.5
        a, b, d = p[:, 1] - p[:, 0], p[:, 2] - p[:, 0], q - p[:, 0]
        area = a[:, 0] * b[:, 1] - b[:, 0] * a[:, 1]
        area[np.abs(area) < 1e-9] = 1e-9
        v = (d[:, 0] * b[:, 1] - b[:, 0] * d[:, 1]) / area
        w = (a[:, 0] * d[:, 1] - d[:, 0] * a[:, 1]) / area
        mixed = lambda of: of[:, 0] * (1 - v - w)[:, None] + of[:, 1] * v[:, None] + of[:, 2] * w[:, None]
        new, p = np.zeros((len(at), 6), np.uint16), mixed(points[faces[t]])
        new[:, 0], new[:, 3:5] = ATLASES[atlas], front(p[:, 0], p[:, 2])
        if atlas == "front":
            new[:, 5] = ANY
        else:
            new[:, 1:3] = np.round(np.clip(mixed(uv[t]), 0, 1) * PLACES)[:, ::-1]
            if regions[folder, atlas] is not None:
                h, w_ = regions[folder, atlas].shape
                new[:, 5] = regions[folder, atlas][np.minimum(new[:, 1] / PLACES * h, h - 1).astype(int), np.minimum(new[:, 2] / PLACES * w_, w_ - 1).astype(int)]
        out[at[:, 0], at[:, 1]] = new
    return out if (out[..., 0] == ATLASES["signs"]).any() else settle(sheet, out)


def settle(sheet, places):
    """Outlines are smooth and half of their width lies outside of the part,
    so a pixel beside an edge can show nothing of the model, or a texel of
    the next part. It takes the place of the nearest pixel that shows what
    it is painted as, and a print goes on up to the edge."""
    painted = {}
    for key, share in zip(sheet.paints, sheet.shares):
        if isinstance(key[0], str) and key[0] not in PRINTED:
            painted[key[0]] = painted.get(key[0], 0) + share
    if not painted:
        return places
    total = np.stack(list(painted.values()))
    own = np.where(total.max(0) > 0, total.argmax(0), -1)
    for i, key in enumerate(sheet.paints):
        if key[0] in painted:
            own[(own < 0) & (sheet.beneath == i)] = list(painted).index(key[0])
    for key, share in zip(sheet.paints, sheet.shares):
        if key[0] in PRINTED:
            # A sign that has texels of its own, such as a letter on a button,
            # keeps them where it covers the pixel. A colorway can print there.
            own[(share > 0.99) & (places[..., 5] == REGIONS.index(key[0]))] = -1
    for i, name in enumerate(painted):
        fits = (own == i) & ((places[..., 5] == REGIONS.index(name)) | (places[..., 5] == ANY))
        lacks = (own == i) & ~fits
        if fits.any() and lacks.any():
            away, (rows, columns) = distance_transform_edt(~fits, return_indices=True)
            lacks &= away <= REACH * sheet.scale
            places[lacks] = places[rows[lacks], columns[lacks]]
    return places


def paint_of(key):
    """One paint of a sheet as look.json holds it."""
    if not isinstance(key[0], str):
        return {"color": "#%02X%02X%02X" % key}
    region, step, plain, dark = key
    paint = {"region": region, "step": step}
    if plain is not None:
        paint["plain"] = "#%02X%02X%02X" % plain
    if dark is not None:
        paint["on"], paint["dark"] = dark[0], "#%02X%02X%02X" % dark[1]
    return paint


def keep(folder, pictures, colors):
    """Writes a controller's pictures for PadForge to put together in any
    colorway. `pictures`: name -> (sheet, what where_on() gave for the
    model or None, the same for its signs or None). A file with nothing in
    it is not written, and one of an earlier run goes."""
    look = {"colors": {k: "#%02X%02X%02X" % tuple(int(round(c)) for c in v) for k, v in colors.items()}, "pictures": {}}
    for name, (sheet, at, signs) in pictures.items():
        write(os.path.join(folder, name + ".map.png"), sheet.maps())
        for ending, atlas, places, down in (("at", "body", at, 1), ("on", None, at, 3), ("signs", "signs", signs, 1)):
            path = os.path.join(folder, name + "." + ending + ".png")
            there = places is not None and (places[..., 5] > 0) & (atlas is None or places[..., 0] == ATLASES[atlas])
            if np.any(there):
                write(path, np.where(there[..., None], places[..., [5, down, down + 1]], 0).astype(np.uint16))
            elif os.path.exists(path):
                os.remove(path)
        look["pictures"][name] = [paint_of(key) for key in sheet.paints]
    with open(os.path.join(folder, "look.json"), "w", encoding="utf-8", newline="\n") as f:
        json.dump(look, f, indent=1)
        f.write("\n")


def crop(image, x=0, y=0):
    """A picture without its empty edges, and where its corner stands when
    the whole stood at x and y."""
    rows, columns = np.nonzero(image[..., 3].any(1))[0], np.nonzero(image[..., 3].any(0))[0]
    top, left = rows[0], columns[0]
    return image[top:rows[-1] + 1, left:columns[-1] + 1], x + int(left), y + int(top)


def write(path, image):
    """A PNG file, packed as small as it goes."""
    cv2.imwrite(path, image, [cv2.IMWRITE_PNG_COMPRESSION, 9])
