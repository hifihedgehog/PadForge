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
A part is its outline in INK, half of it outside of the shape, and its tone
inside that.
"""
import os

import cv2
import numpy as np
from scipy.ndimage import gaussian_filter1d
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

INK = (14, 14, 16)              # every outline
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

# The press look all Valve pads share: a ring and a wash in the pack's blue.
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

class Sheet:
    """A picture that shapes are painted on, one over the other. `origin` is
    the pixel of the point zero."""

    def __init__(self, width, height, origin, scale):
        self.width, self.height, self.origin, self.scale = width, height, origin, scale
        self.rgb, self.alpha = np.zeros((height, width, 3)), np.zeros((height, width))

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

    def paint(self, shape, color):
        """A shape in one tone."""
        if shape.is_empty:
            return
        c, at = self.cover(shape)
        self.rgb[at] = self.rgb[at] * (1 - c)[..., None] + np.array(color, float) * c[..., None]
        self.alpha[at] = self.alpha[at] * (1 - c) + c

    def part(self, shape, color, line=LINE):
        """A shape in one tone with its outline. Returns the area inside the
        outline, for the tones that go over it."""
        self.paint(shape.buffer(line / 2), INK)
        inside = shape.buffer(-line / 2)
        self.paint(inside, color)
        return inside

    def mirror(self):
        """The left half, mirrored onto the right one."""
        half = self.width // 2
        self.rgb[:, half:] = self.rgb[:, :half][:, ::-1]
        self.alpha[:, half:] = self.alpha[:, :half][:, ::-1]

    def image(self):
        """The picture as OpenCV writes it, blue first and with alpha."""
        a = np.maximum(self.alpha, 1e-9)[..., None]
        out = np.dstack([(self.rgb / a)[..., ::-1], self.alpha * 255])
        out[self.alpha <= 0] = 0
        return np.clip(np.round(out), 0, 255).astype(np.uint8)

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


def crop(image, x=0, y=0):
    """A picture without its empty edges, and where its corner stands when
    the whole stood at x and y."""
    rows, columns = np.nonzero(image[..., 3].any(1))[0], np.nonzero(image[..., 3].any(0))[0]
    top, left = rows[0], columns[0]
    return image[top:rows[-1] + 1, left:columns[-1] + 1], x + int(left), y + int(top)


def write(path, image):
    """A PNG file, packed as small as it goes."""
    cv2.imwrite(path, image, [cv2.IMWRITE_PNG_COMPRESSION, 9])
